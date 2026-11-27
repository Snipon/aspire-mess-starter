using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Nop.Core;
using Nop.Core.Http;
using Nop.Core.Http.Extensions;
using Nop.Plugin.ExternalAuth.Staff.Services;
using Nop.Services.Authentication;
using Nop.Services.Authentication.External;
using Nop.Services.Customers;
using Nop.Web.Framework.Controllers;

namespace Nop.Plugin.ExternalAuth.Staff.Controllers;

/// <summary>
/// The login page's "Sign in with staff account" button: a challenge at the provider, then (back from the handler's
/// callback) the staff member's customer is signed in to nopCommerce. Failures go back to the login page with the
/// reason shown there.
/// </summary>
public class StaffAuthenticationController(
    IAuthenticationPluginManager authenticationPluginManager,
    ICustomerRegistrationService customerRegistrationService,
    IStoreContext storeContext,
    IWorkContext workContext,
    StaffAccounts staffAccounts) : BasePluginController
{
    [HttpGet]
    public async Task<IActionResult> Login(string? returnUrl)
    {
        if (!await IsActiveAsync())
        {
            return NotFound();
        }

        var properties = new AuthenticationProperties
        {
            RedirectUri = Url.RouteUrl(StaffAuthenticationDefaults.LoginCallbackRoute, new { returnUrl }),
        };
        properties.SetString(StaffAuthenticationDefaults.ErrorCallback, Url.RouteUrl(NopRouteNames.General.LOGIN, new { returnUrl }));
        return Challenge(properties, StaffAuthenticationDefaults.AuthenticationScheme);
    }

    [HttpGet]
    public async Task<IActionResult> LoginCallback(string? returnUrl)
    {
        if (!await IsActiveAsync())
        {
            return NotFound();
        }

        // The handler put the validated ID token's claims into nopCommerce's external cookie; only this scheme's
        // ticket is accepted. The cookie is not needed past this request.
        var result = await HttpContext.AuthenticateAsync(StaffAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignOutAsync(NopAuthenticationDefaults.ExternalAuthenticationScheme);
        var principal = result.Succeeded ? result.Principal : null;
        var subject = principal?.FindFirst("sub")?.Value;
        if (principal is null || string.IsNullOrEmpty(subject))
        {
            return await FailAsync("The staff sign-in did not complete. Please try again.", returnUrl);
        }

        var identity = new StaffIdentity(
            subject,
            principal.FindFirst("email")?.Value,
            principal.FindFirst("given_name")?.Value,
            principal.FindFirst("family_name")?.Value,
            principal.FindAll("roles").Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal));
        var (customer, error) = await staffAccounts.SignInAsync(identity);
        if (customer is null)
        {
            return await FailAsync(error!, returnUrl);
        }

        // StaffCustomerRegistrationService signs in staff customers only here.
        HttpContext.Items[StaffAuthenticationDefaults.StaffSignInItem] = true;
        return await customerRegistrationService.SignInCustomerAsync(customer, returnUrl ?? string.Empty);
    }

    private async Task<bool> IsActiveAsync() =>
        StaffAuthenticationDefaults.IsConfigured && await authenticationPluginManager.IsPluginActiveAsync(
            StaffAuthenticationDefaults.SystemName, await workContext.GetCurrentCustomerAsync(), (await storeContext.GetCurrentStoreAsync()).Id);

    /// <summary>Back to the login page, which lists the session's external authentication errors.</summary>
    private async Task<IActionResult> FailAsync(string error, string? returnUrl)
    {
        await HttpContext.Session.SetAsync(NopAuthenticationDefaults.ExternalAuthenticationErrorsSessionKey, new List<string> { error });
        return RedirectToRoute(NopRouteNames.General.LOGIN, new { returnUrl });
    }
}
