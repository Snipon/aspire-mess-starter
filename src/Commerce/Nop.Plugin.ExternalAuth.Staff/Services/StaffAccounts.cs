using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Nop.Core;
using Nop.Core.Domain.Customers;
using Nop.Data;
using Nop.Services.Customers;
using Nop.Services.Logging;

namespace Nop.Plugin.ExternalAuth.Staff.Services;

/// <summary>What the ID token says about a staff member.</summary>
public record StaffIdentity(string Subject, string? Email, string? GivenName, string? FamilyName, IReadOnlySet<string> Roles);

/// <summary>
/// nopCommerce customers of staff members. A staff member is found only through an external authentication record of
/// this plugin whose identifier is the provider's subject; an identity is never attached to an existing customer, not
/// by email and not to whoever is signed in (nopCommerce's own <c>IExternalAuthenticationService.AuthenticateAsync</c>
/// does the latter, so it is not used). The first sign-in creates the customer.
/// <para>
/// nopCommerce finds the signed-in customer by the email in its cookie (the first customer with that email), so a staff
/// customer gets an email no other customer has: the token's email when free, otherwise (or without one)
/// <c>staff-{subject}@staff.invalid</c>. Locally the realm's admin has the same email as the install's admin
/// (NOP_ADMIN_EMAIL), so it always gets the second form. The email is set once; later changes at the provider do not
/// reach nopCommerce.
/// </para>
/// <para>
/// The token's roles decide the Administrators role on every sign-in: added with <see cref="StaffAuthenticationDefaults.AdminRole"/>,
/// removed without it. Other roles (the realm's "editor" edits CMS content) give no admin access: such staff are signed
/// in as registered customers, which the admin refuses. The install's admin (NOP_ADMIN_EMAIL), which signs in with a
/// password and has no record, is never changed. Staff customers have no password login (see
/// <see cref="StaffCustomerRegistrationService"/>), so this sync runs on every sign-in they have.
/// </para>
/// </summary>
public partial class StaffAccounts(
    IRepository<ExternalAuthenticationRecord> recordRepository,
    ICustomerService customerService,
    ICustomerRegistrationService customerRegistrationService,
    IStoreContext storeContext,
    ILogger logger)
{
    /// <summary>The staff member's customer with its roles updated, or why they cannot sign in.</summary>
    public async Task<(Customer? Customer, string? Error)> SignInAsync(StaffIdentity identity)
    {
        var customer = await FindAsync(identity.Subject);
        if (customer is null)
        {
            (customer, var error) = await CreateAsync(identity);
            if (customer is null)
            {
                return (null, error);
            }
        }

        if (!customer.Active)
        {
            return (null, "Your nopCommerce account is deactivated.");
        }

        await SyncAdministratorRoleAsync(customer, identity.Roles.Contains(StaffAuthenticationDefaults.AdminRole));
        return (customer, null);
    }

    private async Task<Customer?> FindAsync(string subject)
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

    private async Task<(Customer? Customer, string? Error)> CreateAsync(StaffIdentity identity)
    {
        // Records of customers deleted in the admin point nowhere; the next sign-in starts over.
        if (await RecordsAsync(identity.Subject) is { Count: > 0 } stale)
        {
            await recordRepository.DeleteAsync(stale, publishEvent: false);
        }

        string? email = null;
        foreach (var candidate in new[] { identity.Email, SubjectEmail(identity.Subject) })
        {
            // Deleted customers count too: nopCommerce's lookup by email does not skip them.
            if (CommonHelper.IsValidEmail(candidate) && await customerService.GetCustomerByEmailAsync(candidate) is null)
            {
                email = candidate;
                break;
            }
        }

        if (email is null)
        {
            await logger.WarningAsync($"Staff sign-in of {identity.Subject}: no free email for a new customer.");
            return (null, "No nopCommerce account could be created for you (its email is taken).");
        }

        var customer = await customerService.InsertGuestCustomerAsync();
        customer.FirstName = identity.GivenName;
        customer.LastName = identity.FamilyName;
        var store = await storeContext.GetCurrentStoreAsync();
        // A random password nobody knows: nopCommerce expects one. A password set later (recovery, admin) does not sign
        // a staff customer in either: StaffCustomerRegistrationService refuses every sign-in but the plugin's callback.
        var result = await customerRegistrationService.RegisterCustomerAsync(new CustomerRegistrationRequest(customer,
            email, email, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), PasswordFormat.Hashed, store.Id));
        if (!result.Success)
        {
            await logger.WarningAsync($"Staff sign-in of {identity.Subject}: {string.Join(" ", result.Errors)}");
            return (null, "No nopCommerce account could be created for you.");
        }

        await recordRepository.InsertAsync(new ExternalAuthenticationRecord
        {
            CustomerId = customer.Id,
            ProviderSystemName = StaffAuthenticationDefaults.SystemName,
            ExternalIdentifier = identity.Subject,
            ExternalDisplayIdentifier = identity.Email ?? identity.Subject,
            Email = identity.Email,
        });
        await logger.InformationAsync($"Staff sign-in: created customer {email} for {identity.Subject}.", customer: customer);
        return (customer, null);
    }

    private async Task SyncAdministratorRoleAsync(Customer customer, bool isAdmin)
    {
        if (StaffAuthenticationDefaults.LocalAdminEmail is { Length: > 0 } localAdmin &&
            string.Equals(customer.Email, localAdmin, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var role = await customerService.GetCustomerRoleBySystemNameAsync(NopCustomerDefaults.AdministratorsRoleName)
            ?? throw new NopException("'Administrators' role could not be loaded");
        var hasRole = await customerService.IsInCustomerRoleAsync(customer, role.SystemName, onlyActiveCustomerRoles: false);
        if (isAdmin && !hasRole)
        {
            await customerService.AddCustomerRoleMappingAsync(new CustomerCustomerRoleMapping { CustomerId = customer.Id, CustomerRoleId = role.Id });
            await logger.InformationAsync($"Staff sign-in: {customer.Email} added to Administrators.", customer: customer);
        }
        else if (!isAdmin && hasRole)
        {
            await customerService.RemoveCustomerRoleMappingAsync(customer, role);
            await logger.InformationAsync($"Staff sign-in: {customer.Email} removed from Administrators.", customer: customer);
        }
    }

    /// <summary>The email for a staff customer whose own email is missing or taken; .invalid never receives mail.</summary>
    private static string SubjectEmail(string subject)
    {
        var local = SafeSubject().IsMatch(subject)
            ? subject
            : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(subject)))[..32];
        return $"staff-{local}@staff.invalid";
    }

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex SafeSubject();

    private Task<IList<ExternalAuthenticationRecord>> RecordsAsync(string subject) =>
        recordRepository.GetAllAsync(query => query
            .Where(r => r.ProviderSystemName == StaffAuthenticationDefaults.SystemName && r.ExternalIdentifier == subject)
            .OrderBy(r => r.Id));
}
