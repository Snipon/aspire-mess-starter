using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Nop.Services.Authentication;
using Nop.Services.Authentication.External;

namespace Nop.Plugin.ExternalAuth.Staff.Infrastructure;

/// <summary>
/// The OpenID Connect handler (authorization code flow with the client secret and PKCE, scopes openid profile email).
/// The browser signs in at the authorization endpoint of the discovery document, which the container fetches from
/// <see cref="StaffAuthenticationDefaults.MetadataAddress"/> together with the token endpoint and the signing keys.
/// The ID token must come from <see cref="StaffAuthenticationDefaults.Issuer"/> for this client and is signed with the
/// provider's keys; its claims keep their JWT names (sub, email, roles). The handler signs into nopCommerce's external
/// cookie; <see cref="Controllers.StaffAuthenticationController"/> then signs in the nopCommerce customer.
/// </summary>
public class StaffAuthenticationRegistrar : IExternalAuthenticationRegistrar
{
    public void Configure(AuthenticationBuilder builder)
    {
        if (!StaffAuthenticationDefaults.IsConfigured)
        {
            return;
        }

        builder.AddOpenIdConnect(StaffAuthenticationDefaults.AuthenticationScheme, "Staff account", options =>
        {
            options.MetadataAddress = StaffAuthenticationDefaults.MetadataAddress;
            options.ClientId = StaffAuthenticationDefaults.ClientId;
            options.ClientSecret = StaffAuthenticationDefaults.ClientSecret;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.UsePkce = true;
            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("email");
            options.CallbackPath = StaffAuthenticationDefaults.CallbackPath;
            options.MapInboundClaims = false;
            options.GetClaimsFromUserInfoEndpoint = false; // the ID token has every claim used here
            options.SaveTokens = false;
            options.TokenValidationParameters.ValidIssuer = StaffAuthenticationDefaults.Issuer;
            options.TokenValidationParameters.ValidAudience = StaffAuthenticationDefaults.ClientId;
            options.TokenValidationParameters.NameClaimType = "preferred_username";
            options.TokenValidationParameters.RoleClaimType = "roles";

            // nopCommerce runs on plain http locally, where browsers drop SameSite=None cookies (they need Secure). The
            // code comes back as a top-level GET (not form_post), so the correlation and nonce cookies can be Lax, and
            // they are Secure only over https.
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.NonceCookie.SameSite = SameSiteMode.Lax;
            options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

            options.Events = new OpenIdConnectEvents
            {
                // Cancelled or failed sign-ins (the details are logged by the handler) go back to the login page.
                OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    context.Response.Redirect(context.Properties?.GetString(StaffAuthenticationDefaults.ErrorCallback)
                        ?? NopAuthenticationDefaults.LoginPath.Value ?? "/login");
                    return Task.CompletedTask;
                },
            };
        });
    }
}
