using System.Net;
using System.Net.Http.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal sealed class AnonymousPackage(string root) : WebApplicationFactory<GoogleMapMarketGate>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.UseContentRoot(root);
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production").UseContentRoot(root);
        builder.ConfigureLogging(log => log.ClearProviders());
    }

    public static async Task VerifyAsync(string path)
    {
        var package = Path.GetFullPath(path);
        if (File.ReadAllText(Path.Combine(package, "Kafe2.AnonymousPreview")) != "anonymous-only-v1" ||
            !File.ReadAllBytes(Path.Combine(package, "Kafe2.Web.dll"))
                .SequenceEqual(File.ReadAllBytes(typeof(GoogleMapMarketGate).Assembly.Location)))
            throw new InvalidOperationException("Expected the marked package with the tested Web assembly.");
        foreach (var template in new[] { "ui13-enter.html", "ui13-organization.html", "ui13-customer.html" })
            if (!File.Exists(Path.Combine(package, "wwwroot", template)))
                throw new InvalidOperationException("Missing portal template.");

        await using var host = new AnonymousPackage(package);
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false
        });
        client.DefaultRequestHeaders.Add("Origin", "https://localhost");
        var services = host.Services.GetRequiredService<IServiceProviderIsService>();
        if (services.IsService(typeof(KafeDbContext)) || services.IsService(typeof(OrganizationSessions)) ||
            services.IsService(typeof(CustomerSessions)))
            throw new InvalidOperationException("Unexpected portal services.");

        foreach (var asset in new[] { "index.html", "hosted-preview.css", "hosted-preview.js" })
        {
            using var response = await client.GetAsync(asset == "index.html" ? "/" : "/" + asset);
            var expected = File.ReadAllBytes(Path.Combine("deploy", "preview", asset));
            if (response.StatusCode != HttpStatusCode.OK || response.Headers.Contains("Set-Cookie") ||
                !(await response.Content.ReadAsByteArrayAsync()).SequenceEqual(expected))
                throw new InvalidOperationException("Anonymous asset mismatch: " + asset);
        }
        foreach (var url in new[] { "/enter", "/ui13-enter.html", "/admin/login", "/marketer/login", "/owner/login", "/login" })
        {
            using var response = await client.GetAsync(url);
            ExpectClosed(response, url);
        }
        foreach (var url in new[] { "/ui13/organization/signin", "/ui13/organization/manager/signin",
            "/ui13/organization/owner/signin", "/ui13/organization/marketer/signin",
            "/ui13/customer/challenge", "/ui13/customer/signin" })
        {
            using var response = await client.PostAsJsonAsync(url, new {});
            ExpectClosed(response, url);
        }
        Console.WriteLine("PASS published anonymous homepage and assets, no portal routes, redirects or cookies");
    }

    private static void ExpectClosed(HttpResponseMessage response, string url)
    {
        if (response.StatusCode != HttpStatusCode.NotFound || response.Headers.Location is not null ||
            response.Headers.Contains("Set-Cookie"))
            throw new InvalidOperationException("Expected closed anonymous route: " + url);
    }
}
