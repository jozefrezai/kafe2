using System.Net;
using System.Net.Http.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal sealed class IsolatedStagePackage(string root):WebApplicationFactory<GoogleMapMarketGate>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.UseContentRoot(root);
        // Intentionally supply old normal-portal settings but NO isolated-stage proof.
        builder.ConfigureHostConfiguration(c=>c.AddInMemoryCollection(new Dictionary<string,string?>{
            ["NormalPortal:Enabled"]="true",["ConnectionStrings:NormalPortal"]="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Encrypt=True"
        }));
        return base.CreateHost(builder);
    }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production").UseContentRoot(root);builder.ConfigureLogging(l=>l.ClearProviders());
    }
    public static async Task VerifyAsync(string package)
    {
        var root=Path.GetFullPath(package);
        if(File.ReadAllText(Path.Combine(root,IsolatedStageProfile.MarkerFile))!=IsolatedStageProfile.MarkerValue ||
            File.Exists(Path.Combine(root,"Kafe2.AnonymousPreview")) ||
            !File.ReadAllBytes(Path.Combine(root,"Kafe2.Web.dll")).SequenceEqual(File.ReadAllBytes(typeof(GoogleMapMarketGate).Assembly.Location)))
            throw new InvalidOperationException("Expected isolated staging package with exact tested assembly.");
        await using var host=new IsolatedStagePackage(root);
        using var valid=host.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("https://kafe2-test.runasp.net"),AllowAutoRedirect=false,HandleCookies=false});
        valid.DefaultRequestHeaders.Add("Origin","https://kafe2-test.runasp.net");
        var services=host.Services.GetRequiredService<IServiceProviderIsService>();
        if(services.IsService(typeof(KafeDbContext))||services.IsService(typeof(OrganizationSessions))||services.IsService(typeof(CustomerSessions)))throw new InvalidOperationException("An unverified stage registered database or identity services.");
        foreach(var page in new[]{"/","/enter","/admin/login","/marketer/login","/owner/login","/login"}){
            using var response=await valid.GetAsync(page);var html=await response.Content.ReadAsStringAsync();
            if(response.StatusCode!=HttpStatusCode.OK||response.Headers.Contains("Set-Cookie")||
                (page=="/enter"&&!html.Contains("data-ready=\"false\""))||
                (page.EndsWith("login")&&(!html.Contains("<input disabled")||html.Contains("<script",StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("Wrong unconfigured stage page: "+page);
        }
        using(var response=await valid.PostAsJsonAsync("/ui13/organization/signin",new {}))
            if(response.StatusCode!=HttpStatusCode.ServiceUnavailable||response.Headers.Contains("Set-Cookie"))throw new InvalidOperationException("Unconfigured stage sign-in must remain unavailable.");
        foreach(var address in new[]{"http://kafe2-test.runasp.net","https://kafe2.runasp.net","https://kafe2-test.runasp.net.evil.example","https://kafe2-test.runasp.net:444"}){
            using var other=host.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri(address),AllowAutoRedirect=false,HandleCookies=false});
            using var response=await other.GetAsync("/");if(response.StatusCode!=HttpStatusCode.Forbidden||response.Headers.Contains("Set-Cookie"))throw new InvalidOperationException("Stage accepted wrong authority.");
        }
        using var noOrigin=host.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("https://kafe2-test.runasp.net"),AllowAutoRedirect=false,HandleCookies=false});
        using(var response=await noOrigin.PostAsJsonAsync("/ui13/organization/signin",new {}))
            if(response.StatusCode!=HttpStatusCode.Forbidden||response.Headers.Contains("Set-Cookie"))throw new InvalidOperationException("Stage accepted missing Origin.");
        Console.WriteLine("PASS isolated staging package: approved HTTPS host only, all four roles disabled, no provider/database, wrong host/Origin rejected.");
    }
}
