using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nop.Core.Infrastructure;
using Nop.Plugin.ExternalAuth.Staff.Services;

namespace Nop.Plugin.ExternalAuth.Staff.Infrastructure;

public class NopStartup : INopStartup
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<StaffAccounts>();
    }

    public void Configure(IApplicationBuilder application)
    {
    }

    public int Order => 3000;
}
