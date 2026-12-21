using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

sealed class CustomerRouteHost(string connection, IDataProtectionProvider protector, Guid? enabledCity = null) : WebApplicationFactory<GoogleMapMarketGate>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(c => c.AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["NormalPortal:Enabled"] = "true",
            ["ConnectionStrings:NormalPortal"] = connection,
            ["NormalPublicDiscovery:Enabled"] = enabledCity.HasValue ? "true" : "false",
            ["NormalPublicDiscovery:CityId"] = enabledCity?.ToString("D")
        }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web"));
        builder.ConfigureLogging(log => log.ClearProviders());
        builder.ConfigureServices(s => s.AddSingleton(protector));
    }
}
