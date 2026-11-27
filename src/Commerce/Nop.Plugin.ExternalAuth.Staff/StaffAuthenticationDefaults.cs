namespace Nop.Plugin.ExternalAuth.Staff;

public static class StaffAuthenticationDefaults
{
    /// <summary>The plugin's system name (plugin.json); also the provider of the staff's external authentication records.</summary>
    public const string SystemName = "ExternalAuth.Staff";

    /// <summary>The OpenID Connect handler's authentication scheme.</summary>
    public const string AuthenticationScheme = "Staff";

    /// <summary>Where the identity provider sends the browser back to (the client's redirect URI).</summary>
    public const string CallbackPath = "/signin-oidc-staff";

    /// <summary>The identity provider's role that grants nopCommerce's Administrators role.</summary>
    public const string AdminRole = "admin";

    /// <summary>Authentication property: where a failed sign-in at the provider returns to (the login page).</summary>
    public const string ErrorCallback = "ErrorCallback";

    /// <summary>HttpContext item the plugin's callback sets: the only request that may sign in a staff customer.</summary>
    public const string StaffSignInItem = "ExternalAuth.Staff.SignIn";

    public const string LoginRoute = "Plugin.ExternalAuth.Staff.Login";

    public const string LoginCallbackRoute = "Plugin.ExternalAuth.Staff.LoginCallback";

    /// <summary>Client id at the identity provider; without it the plugin stays off (no scheme, no button).</summary>
    public static string ClientId => Environment.GetEnvironmentVariable("OIDC_CLIENT_ID") ?? string.Empty;

    public static string ClientSecret => Environment.GetEnvironmentVariable("OIDC_CLIENT_SECRET") ?? string.Empty;

    /// <summary>The issuer the tokens must carry (the provider's public URL, which the browser also signs in at).</summary>
    public static string Issuer => (Environment.GetEnvironmentVariable("OIDC_ISSUER") ?? string.Empty).TrimEnd('/');

    /// <summary>
    /// The discovery document, by default under <see cref="Issuer"/>. Locally the container reaches the provider on
    /// another host than the browser; the provider then lists that host for the back-channel endpoints (token, keys).
    /// </summary>
    public static string MetadataAddress =>
        Environment.GetEnvironmentVariable("OIDC_METADATA_ADDRESS") is { Length: > 0 } address
            ? address
            : $"{Issuer}/.well-known/openid-configuration";

    /// <summary>The break-glass admin of the install (email/password login), whose roles this plugin never touches.</summary>
    public static string LocalAdminEmail => Environment.GetEnvironmentVariable("NOP_ADMIN_EMAIL") ?? string.Empty;

    public static bool IsConfigured => ClientId.Length > 0 && ClientSecret.Length > 0 && Issuer.Length > 0;
}
