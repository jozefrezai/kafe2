using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantModelHttpFixture(Uri Address, int Status, string MediaType,
    byte[] Body, TimeSpan Delay, Uri? Redirect = null, bool ConnectionFails = false);

/// <summary>In-memory rehearsal. This sealed handler never delegates to sockets, redirects or real credentials.</summary>
public sealed class RestaurantModelFixtureHandler : HttpMessageHandler
{
    private readonly Dictionary<string, RestaurantModelHttpFixture> fixtures;
    public RestaurantModelFixtureHandler(IEnumerable<RestaurantModelHttpFixture> scripts)
    {
        fixtures = scripts.Take(17).ToDictionary(x => x.Address.AbsoluteUri, StringComparer.Ordinal);
        if(fixtures.Count>16 || fixtures.Values.Any(x=>x.Body.Length>65536 || x.Delay<TimeSpan.Zero ||
            x.Delay>TimeSpan.FromSeconds(10) || x.Status is <100 or >599))
            throw new ArgumentException("Invalid rehearsal response fixture.",nameof(scripts));
        foreach(var key in fixtures.Keys.ToArray())
            fixtures[key] = fixtures[key] with { Body=fixtures[key].Body.ToArray() };
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(request.RequestUri is null || request.Method!=HttpMethod.Post ||
            request.Headers.Authorization is not null || !fixtures.TryGetValue(request.RequestUri.AbsoluteUri,out var item))
            return new(HttpStatusCode.ServiceUnavailable);
        await Task.Delay(item.Delay,ct);
        if(item.ConnectionFails) throw new HttpRequestException("Simulated connection failure.");
        var response=new HttpResponseMessage((HttpStatusCode)item.Status){Content=new ByteArrayContent(item.Body)};
        response.Content.Headers.ContentType=MediaTypeHeaderValue.Parse(item.MediaType);
        response.Headers.Location=item.Redirect;
        return response;
    }
}

public static class RestaurantModelHttpRehearsal
{
    public static async Task<RestaurantTextEnvelope> RunAsync(RestaurantModelFixtureHandler fixture,
        RestaurantModelRoutePlan plan,Guid branch,RestaurantModelPurpose purpose,Guid revision,
        string approvedPrompt,string fixtureInput,int outputTokens,int totalTokens,TimeSpan timeout,
        CancellationToken ct=default)
    {
        var body=RestaurantModelRequestRehearsal.Build(plan,branch,purpose,revision,
            approvedPrompt,fixtureInput,outputTokens,totalTokens);
        if(body is null)
            return new(RestaurantTextEnvelopeState.Invalid);
        using var client=new HttpClient(fixture,disposeHandler:false){Timeout=Timeout.InfiniteTimeSpan};
        using var message=new HttpRequestMessage(HttpMethod.Post,plan.Address){
            Content=new StringContent(body,Encoding.UTF8,"application/json")
        };
        return await RestaurantModelHttpWire.SendAsync(client,message,outputTokens,totalTokens,timeout,ct);
    }
}
