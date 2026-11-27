using Microsoft.AspNetCore.Mvc;
using Nop.Web.Framework.Components;

namespace Nop.Plugin.ExternalAuth.Staff.Components;

/// <summary>The "Sign in with staff account" button among the login page's external methods.</summary>
public class StaffAuthenticationViewComponent : NopViewComponent
{
    public IViewComponentResult Invoke() => View("~/Plugins/ExternalAuth.Staff/Views/PublicInfo.cshtml");
}
