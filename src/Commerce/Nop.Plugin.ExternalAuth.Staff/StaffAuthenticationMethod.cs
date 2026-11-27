using Nop.Core.Domain.Customers;
using Nop.Plugin.ExternalAuth.Staff.Components;
using Nop.Services.Authentication.External;
using Nop.Services.Configuration;
using Nop.Services.Plugins;

namespace Nop.Plugin.ExternalAuth.Staff;

/// <summary>
/// Staff sign-in to nopCommerce (in practice its admin) at the identity provider's staff realm, configured by the
/// OIDC_* environment variables (<see cref="StaffAuthenticationDefaults"/>). Installing activates the method; without
/// OIDC_CLIENT_ID it registers no authentication scheme and shows no button, so only the password login exists.
/// </summary>
public class StaffAuthenticationMethod(ISettingService settingService) : BasePlugin, IExternalAuthenticationMethod
{
    public Type? GetPublicViewComponent() =>
        StaffAuthenticationDefaults.IsConfigured ? typeof(StaffAuthenticationViewComponent) : null;

    public override async Task InstallAsync()
    {
        var settings = await settingService.LoadSettingAsync<ExternalAuthenticationSettings>();
        if (!settings.ActiveAuthenticationMethodSystemNames.Contains(StaffAuthenticationDefaults.SystemName))
        {
            settings.ActiveAuthenticationMethodSystemNames.Add(StaffAuthenticationDefaults.SystemName);
            await settingService.SaveSettingAsync(settings, s => s.ActiveAuthenticationMethodSystemNames);
        }

        await base.InstallAsync();
    }

    public override async Task UninstallAsync()
    {
        var settings = await settingService.LoadSettingAsync<ExternalAuthenticationSettings>();
        if (settings.ActiveAuthenticationMethodSystemNames.Remove(StaffAuthenticationDefaults.SystemName))
        {
            await settingService.SaveSettingAsync(settings, s => s.ActiveAuthenticationMethodSystemNames);
        }

        await base.UninstallAsync();
    }
}
