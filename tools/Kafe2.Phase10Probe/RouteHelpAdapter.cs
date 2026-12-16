
using Kafe2.Infrastructure.RestaurantWeb;
internal sealed class RouteHelpAdapter(SyntheticReply reply):IRestaurantSyntheticAdapter
{
    internal List<string> Models {get;}=[];
    public Task<SyntheticReply> TryAsync(SyntheticCandidate candidate,CancellationToken ct)
    { Models.Add(candidate.ModelCode); return Task.FromResult(reply); }
}
