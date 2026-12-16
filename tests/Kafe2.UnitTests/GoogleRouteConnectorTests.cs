using System.Net;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GoogleRouteConnectorTests
{
    private static readonly RoutePoint A = new(28.91m, 50.84m), B = new(28.92m, 50.83m);

    [Fact]
    public async Task ContractRequestsOnlyDistanceAndDurationAndReadsFractionalSeconds()
    {
        var stub = new Stub("""{"routes":[{"distanceMeters":1300,"duration":"350.125s"}]}""");
        using var http = new HttpClient(stub);
        var route = await new GoogleRouteConnector(http, "synthetic-only-key", true).FindAsync(A, B, RouteMode.Walking);
        Assert.Equal(RouteResultStatus.Available, route.Status);
        Assert.Equal(1300, route.DistanceMetres);
        Assert.Equal(TimeSpan.FromSeconds(350.125), route.Duration);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task NoNetworkWhenDisabledOrCoordinatesInvalid()
    {
        var stub = new Stub("{}");
        using var http = new HttpClient(stub);
        Assert.Equal(RouteResultStatus.Disabled, (await new GoogleRouteConnector(http).FindAsync(A, B, RouteMode.Walking)).Status);
        Assert.Equal(RouteResultStatus.Invalid, (await new GoogleRouteConnector(http, "synthetic-only-key", true)
            .FindAsync(new(100, 0), B, RouteMode.Walking)).Status);
        Assert.Equal(0, stub.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "", RouteResultStatus.QuotaOrDenied)]
    [InlineData(HttpStatusCode.OK, """{"routes":[]}""", RouteResultStatus.NoRoute)]
    [InlineData(HttpStatusCode.OK, """{"routes":[{"distanceMeters":"wrong","duration":"5s"}]}""", RouteResultStatus.Unavailable)]
    public async Task FailureDoesNotInventRoute(HttpStatusCode status, string body, RouteResultStatus expected)
    {
        using var http = new HttpClient(new Stub(body, status));
        Assert.Equal(expected, (await new GoogleRouteConnector(http, "synthetic-only-key", true)
            .FindAsync(A, B, RouteMode.Walking)).Status);
    }

    private sealed class Stub(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://routes.googleapis.com/directions/v2:computeRoutes", request.RequestUri!.AbsoluteUri);
            Assert.Equal("routes.distanceMeters,routes.duration", Assert.Single(request.Headers.GetValues("X-Goog-FieldMask")));
            Assert.Equal("synthetic-only-key", Assert.Single(request.Headers.GetValues("X-Goog-Api-Key")));
            var sent = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Contains("WALK", sent);
            Assert.Contains("28.91", sent);
            return new(status) { Content = new StringContent(body) };
        }
    }
}
