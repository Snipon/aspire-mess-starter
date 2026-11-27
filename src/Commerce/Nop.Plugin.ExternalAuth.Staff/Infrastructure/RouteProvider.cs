using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Nop.Web.Framework.Mvc.Routing;

namespace Nop.Plugin.ExternalAuth.Staff.Infrastructure;

/// <summary>
/// The login page's button starts at /staff-login; the provider returns to the handler's callback path
/// (<see cref="StaffAuthenticationDefaults.CallbackPath"/>), which then redirects to /staff-login/callback.
/// </summary>
public class RouteProvider : IRouteProvider
{
    public void RegisterRoutes(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapControllerRoute(StaffAuthenticationDefaults.LoginRoute, "staff-login",
            new { controller = "StaffAuthentication", action = "Login" });
        endpointRouteBuilder.MapControllerRoute(StaffAuthenticationDefaults.LoginCallbackRoute, "staff-login/callback",
            new { controller = "StaffAuthentication", action = "LoginCallback" });
    }

    public int Priority => 0;
}
