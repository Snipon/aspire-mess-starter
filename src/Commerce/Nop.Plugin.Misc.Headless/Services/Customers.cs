using System.Text;
using Nop.Core;
using Nop.Core.Domain.Customers;
using Nop.Data;
using Nop.Services.Customers;

namespace Nop.Plugin.Misc.Headless.Services;

/// <summary>
/// Shop customers sign in at the identity provider, not in nopCommerce. Each one owns their orders through a guest
/// customer (active, no password, so it can never sign in here) linked by an external authentication record of this
/// plugin with the provider's subject as its identifier. The customer's email (self-asserted at registration) is
/// copied onto the customer for the admin's order screens.
/// </summary>
public class Customers(IRepository<ExternalAuthenticationRecord> recordRepository, ICustomerService customerService)
{
    public static bool IsValidSubject(string subject) =>
        subject.Length > 0 && Encoding.UTF8.GetByteCount(subject) <= 255 && !subject.Any(c => c < 0x20 || c == 0x7F);

    public async Task<Customer?> FindAsync(string subject)
    {
        foreach (var record in await RecordsAsync(subject))
        {
            var customer = await customerService.GetCustomerByIdAsync(record.CustomerId);
            if (customer is { Deleted: false })
            {
                return customer;
            }
        }

        return null;
    }

    public async Task<Customer> FindOrCreateAsync(string subject, string email)
    {
        if (await FindAsync(subject) is { } existing)
        {
            return existing;
        }

        // Records of customers deleted in the admin (or by the guest clean-up task) point nowhere; replace them.
        if (await RecordsAsync(subject) is { Count: > 0 } stale)
        {
            await recordRepository.DeleteAsync(stale, publishEvent: false);
        }

        var customer = await customerService.InsertGuestCustomerAsync();
        var validEmail = CommonHelper.IsValidEmail(email) ? email : null;
        if (validEmail is not null)
        {
            customer.Email = validEmail;
            await customerService.UpdateCustomerAsync(customer);
        }

        await recordRepository.InsertAsync(new ExternalAuthenticationRecord
        {
            CustomerId = customer.Id,
            ProviderSystemName = HeadlessDefaults.SystemName,
            ExternalIdentifier = subject,
            ExternalDisplayIdentifier = subject,
            Email = validEmail,
        });
        return customer;
    }

    private Task<IList<ExternalAuthenticationRecord>> RecordsAsync(string subject) =>
        recordRepository.GetAllAsync(query => query
            .Where(r => r.ProviderSystemName == HeadlessDefaults.SystemName && r.ExternalIdentifier == subject)
            .OrderBy(r => r.Id));
}
