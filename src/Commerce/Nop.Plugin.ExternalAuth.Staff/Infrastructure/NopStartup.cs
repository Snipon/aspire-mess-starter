using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nop.Core.Infrastructure;
using Nop.Plugin.ExternalAuth.Staff.Services;
using Nop.Services.Customers;

namespace Nop.Plugin.ExternalAuth.Staff.Infrastructure;

public class NopStartup : INopStartup
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<StaffAccounts>();
        // Replaces nopCommerce's registration (Order 2000 < this startup's): staff customers have no password login.
        services.AddScoped<ICustomerRegistrationService, StaffCustomerRegistrationService>();
    }

    public void Configure(IApplicationBuilder application)
    {
    }

    public int Order => 3000;
}
