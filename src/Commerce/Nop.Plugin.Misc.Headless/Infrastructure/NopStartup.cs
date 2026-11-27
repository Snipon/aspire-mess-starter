using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nop.Core.Infrastructure;
using Nop.Plugin.Misc.Headless.Services;

namespace Nop.Plugin.Misc.Headless.Infrastructure;

public class NopStartup : INopStartup
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ProductExporter>();
        services.AddScoped<Customers>();
        services.AddScoped<DemoCatalog>();
    }

    public void Configure(IApplicationBuilder application)
    {
    }

    public int Order => 3000;
}
