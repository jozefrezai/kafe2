using Kafe2.Infrastructure;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class StageIsolationGuardTests
{
    private const string Host = "kafe2-test.runasp.net";
    private const string Origin = "https://" + Host;
    private const string Target = "Server=db89674.databaseasp.net;Database=db89674;";

    private static HttpRequest Request(string method, string host, string? origin)
    {
        var request = new DefaultHttpContext().Request;
        request.Method = method;
        request.Scheme = "https";
        request.Host = new HostString(host);
        if (origin != null) request.Headers.Origin = origin;
        return request;
    }

    [Fact]
    public void OnlyStageHttpsAuthorityIsAccepted()
    {
        Assert.True(StageIsolationGuard.AllowsRequest(Request("GET", Host, null)));
        Assert.True(StageIsolationGuard.AllowsRequest(Request("HEAD", Host + ":443", null)));
        Assert.True(StageIsolationGuard.AllowsRequest(Request("POST", Host, Origin)));
        foreach (var other in new[] { "kafe2.runasp.net", "kafe2-preview.runasp.net",
                     Host + ":444", Host + ".invalid", "localhost" })
            Assert.False(StageIsolationGuard.AllowsRequest(Request("GET", other, null)));
        var plain = Request("POST", Host, Origin);
        plain.Scheme = "http";
        plain.Headers["X-Forwarded-Proto"] = "https";
        Assert.False(StageIsolationGuard.AllowsRequest(plain));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public void MutationsRequireOneCanonicalOrigin(string method)
    {
        foreach (var origin in new string?[] { null, "", "null", "https://kafe2.runasp.net",
                     "http://" + Host, Origin + "/", Origin + ":444" })
            Assert.False(StageIsolationGuard.AllowsRequest(Request(method, Host, origin)));
        var repeated = Request(method, Host, Origin);
        repeated.Headers.Append("Origin", Origin);
        Assert.False(StageIsolationGuard.AllowsRequest(repeated));
        Assert.True(StageIsolationGuard.AllowsRequest(Request(method, Host, Origin)));
    }

    [Fact]
    public void SqlTargetRequiresIsolatedCatalogAndValidatedTls()
    {
        Assert.True(StageIsolationGuard.AllowsSqlTarget(Target + "Encrypt=True;TrustServerCertificate=False"));
        Assert.True(StageIsolationGuard.AllowsSqlTarget(Target + "Encrypt=Strict"));
        foreach (var value in new string?[] {
            null, "", "bad syntax", Target, Target + "Encrypt=Optional",
            Target + "Encrypt=True;TrustServerCertificate=True",
            Target + "Encrypt=True;HostNameInCertificate=other.invalid",
            Target + "Encrypt=True;Failover Partner=other.invalid",
            "Server=db88244.databaseasp.net;Database=db89674;Encrypt=True",
            "Server=db89674.databaseasp.net;Database=db88244;Encrypt=True",
            "Server=db88244.databaseasp.net;Database=db88244;Encrypt=True"
        })
            Assert.False(StageIsolationGuard.AllowsSqlTarget(value));
    }
}
