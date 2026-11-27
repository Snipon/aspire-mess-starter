using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Routing;
using Nop.Core;
using Nop.Core.Domain.Customers;
using Nop.Core.Events;
using Nop.Core.Http;
using Nop.Core.Http.Extensions;
using Nop.Data;
using Nop.Services.Authentication;
using Nop.Services.Authentication.MultiFactor;
using Nop.Services.Common;
using Nop.Services.Customers;
using Nop.Services.Localization;
using Nop.Services.Logging;
using Nop.Services.Messages;
using Nop.Services.Orders;
using Nop.Services.Security;

namespace Nop.Plugin.ExternalAuth.Staff.Services;

/// <summary>
/// nopCommerce's registration service, except that staff customers (those with an external authentication record of
/// this plugin) are signed in only by the plugin's callback, where the provider's roles were just applied. Every other
/// sign-in of nopCommerce ends in <see cref="SignInCustomerAsync"/> (password login, password recovery, password change,
/// two-factor), so a password a staff customer got there (recovery mail, set by an admin) never signs them in and
/// cannot keep roles the provider took away. The install's admin has no record and keeps its password login.
/// </summary>
public class StaffCustomerRegistrationService(
    CustomerSettings customerSettings,
    IActionContextAccessor actionContextAccessor,
    IAuthenticationService authenticationService,
    ICustomerActivityService customerActivityService,
    ICustomerService customerService,
    IEncryptionService encryptionService,
    IEventPublisher eventPublisher,
    IGenericAttributeService genericAttributeService,
    ILocalizationService localizationService,
    IMultiFactorAuthenticationPluginManager multiFactorAuthenticationPluginManager,
    INewsLetterSubscriptionService newsLetterSubscriptionService,
    INotificationService notificationService,
    IPermissionService permissionService,
    IRewardPointService rewardPointService,
    IShoppingCartService shoppingCartService,
    IStoreContext storeContext,
    IUrlHelperFactory urlHelperFactory,
    IWorkContext workContext,
    IWorkflowMessageService workflowMessageService,
    RewardPointsSettings rewardPointsSettings,
    IRepository<ExternalAuthenticationRecord> recordRepository,
    ILogger logger)
    : CustomerRegistrationService(customerSettings, actionContextAccessor, authenticationService, customerActivityService,
        customerService, encryptionService, eventPublisher, genericAttributeService, localizationService,
        multiFactorAuthenticationPluginManager, newsLetterSubscriptionService, notificationService, permissionService,
        rewardPointService, shoppingCartService, storeContext, urlHelperFactory, workContext, workflowMessageService,
        rewardPointsSettings)
{
    public override async Task<IActionResult> SignInCustomerAsync(Customer customer, string returnUrl, bool isPersist = false)
    {
        var httpContext = _actionContextAccessor.ActionContext?.HttpContext;
        if (httpContext?.Items.ContainsKey(StaffAuthenticationDefaults.StaffSignInItem) != true && await IsStaffAsync(customer))
        {
            await logger.WarningAsync($"Refused a sign-in of staff customer {customer.Email} other than through the staff sign-in.", customer: customer);
            if (httpContext is not null)
            {
                await httpContext.Session.SetAsync(NopAuthenticationDefaults.ExternalAuthenticationErrorsSessionKey,
                    new List<string> { "Staff accounts sign in with \"Sign in with staff account\" only." });
            }

            return new RedirectToRouteResult(NopRouteNames.General.LOGIN, new { returnUrl });
        }

        return await base.SignInCustomerAsync(customer, returnUrl, isPersist);
    }

    private async Task<bool> IsStaffAsync(Customer customer) =>
        (await recordRepository.GetAllAsync(query => query.Where(r =>
            r.CustomerId == customer.Id && r.ProviderSystemName == StaffAuthenticationDefaults.SystemName))).Count > 0;
}
