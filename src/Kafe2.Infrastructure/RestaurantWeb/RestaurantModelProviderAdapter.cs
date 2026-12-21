namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Internal recipient for a durably claimed, verified model request. Not registered by the web app.</summary>
internal sealed class RestaurantModelProviderAdapter(HttpMessageHandler handler, TimeProvider clock) : IDisposable
{
    private readonly HttpClient client = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    internal static RestaurantModelProviderAdapter CreateSocketAdapter(TimeProvider clock) =>
        new(RestaurantModelHttpWire.CreateProviderHandler(), clock);

    internal async Task<RestaurantTextEnvelope> DispatchAsync(RestaurantModelDispatchPermit permit,
        RestaurantModelRoutePlan route, Guid requestId, string approvedPrompt, string input, int outputTokens,
        ModelDispatchCredential? credential, Func<ModelBudgetHold,CancellationToken,Task<bool>> claim,
        TimeSpan timeout, CancellationToken ct=default)
    {
        if(timeout<=TimeSpan.Zero || timeout>TimeSpan.FromSeconds(3))
            return new(RestaurantTextEnvelopeState.Invalid);
        ct.ThrowIfCancellationRequested();
        using var request=permit.Prepare(route,requestId,approvedPrompt,input,outputTokens,clock.GetUtcNow(),credential);
        if(request is null || !await claim(permit.Hold,ct) || !permit.IsCurrent(clock.GetUtcNow()))
            return new(RestaurantTextEnvelopeState.Invalid);
        return await RestaurantModelHttpWire.SendAsync(client,request,outputTokens,permit.Hold.Units,timeout,ct);
    }

    public void Dispose()=>client.Dispose();
}
