using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

internal static class Step03E
{
    internal static async Task Verify(NormalFactory auth, NormalFactory legacy, Actor owner, Branch own,
        Branch other, Func<byte[],string> code)
    {
        static void Expect(bool ok,string what){if(!ok)throw new CheckFailed(what);}
        var endpoints=auth.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e=>e.RoutePattern.RawText?.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var client=auth.CreateClient(new WebApplicationFactoryClientOptions{
            BaseAddress=new Uri("https://localhost"), AllowAutoRedirect=false, HandleCookies=true});
        client.DefaultRequestHeaders.Add("Origin","https://localhost");
        const string area="/ui13/organization/owner";
        const string branches=area+"/branches";
        Expect(own.CityId==other.CityId && own.BusinessId!=other.BusinessId,"fixture scope");
        Expect((await client.GetAsync(branches)).StatusCode==HttpStatusCode.Unauthorized,"anonymous list");
        using var login=await client.PostAsJsonAsync(area+"/signin",new {owner.Login,owner.Password,code=code(owner.Secret)});
        Expect(login.StatusCode==HttpStatusCode.NoContent,"owner login");
        var list=await client.GetFromJsonAsync<JsonElement[]>(branches);
        Expect(list is {Length:1} && list[0].GetProperty("id").GetGuid()==own.Id,"owner list");
        var details=await client.GetFromJsonAsync<JsonElement>(branches+"/"+own.Id);
        Expect(details.GetProperty("name").GetString()==own.Name,"own detail");
        var outside=await client.GetAsync(branches+"/"+other.Id);
        Expect(outside.StatusCode==HttpStatusCode.NotFound && (await outside.Content.ReadAsByteArrayAsync()).Length==0,"out of scope");
        Console.WriteLine("PASS normal in-process HTTPS: anonymous 401, owner list only its own branch, own detail 200, second same-city owner branch 404 empty");
        Expect((await client.PostAsJsonAsync(area+"/signout",new {})).StatusCode==HttpStatusCode.NoContent &&
            (await client.GetAsync(branches)).StatusCode==HttpStatusCode.Unauthorized,"post logout");
        Console.WriteLine("PASS after owner signout: branch list 401");
        foreach(var route in new[]{"/api/discovery/ops/signin","/api/discovery/cafe-enrollment/signin",
                 "/api/discovery/cafe-enrollment/profile","/api/discovery/cafe-enrollment/logout"})
            Console.WriteLine($"Normal host registered {route}: {endpoints.Contains(route)}");
        Expect(endpoints.Contains(branches),"route table check");
        legacy.UseKestrel(k=>k.Listen(IPAddress.Loopback,0));
        using var web=legacy.CreateClient();
        var origin=web.BaseAddress!;
        Expect(origin.IsLoopback && origin.Scheme=="http","loopback");
        var runner=new ProcessStartInfo("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        runner.ArgumentList.Add("tests/Kafe2.Step03A/legacy03e.cjs");
        runner.ArgumentList.Add(origin.GetLeftPart(UriPartial.Authority));
        using var node=Process.Start(runner)!;
        var output=node.StandardOutput.ReadToEndAsync();
        var errors=node.StandardError.ReadToEndAsync();
        await node.WaitForExitAsync();
        Console.Write(await output);
        Console.Write(await errors);
        Expect(node.ExitCode==0,"legacy browser");
        if (!endpoints.Contains("/api/discovery/cafe-enrollment/profile"))
        {
            Console.WriteLine("OPEN: enrollment profile not mapped on normal host. No draft saved or restarted.");
            Environment.ExitCode=2;
        }
    }
}
