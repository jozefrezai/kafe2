using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OrganizationPortalBearerTests
{
    private static readonly OrganizationPortalRole[] Roles=Enum.GetValues<OrganizationPortalRole>();
    private static readonly string[] Prefixes=["o1.m.","o1.k.","o1.o."];
    private static readonly byte[] FixtureBytes=Enumerable.Range(0,32).Select(x=>(byte)x).ToArray();
    private static string?[] Malformed(string value)=>[null,"",value[5..],value.ToUpperInvariant(),value[..5]+value[5..].ToLowerInvariant(),
        value+" "," "+value,value[..^1],value+"0",value.Replace("o1.","o2."),value.Replace("o1.","o1/"),value[..^1]+"Ｇ",value[..^1]+"g",
        value[..^1]+"\0",value[..^1]+"\n",value[..^1]+"\u202e"];

    [Fact]
    public void ActualCanonicalDigestIncludesDomainAndEntireRoleToken()
    {
        var digests=new HashSet<string>();
        var hex=Convert.ToHexString(FixtureBytes);
        for(int i=0;i<Roles.Length;i++)
        {
            var role=Roles[i];var token=OrganizationPortalBearer.FromRandom(role,FixtureBytes);
            Assert.Equal(Prefixes[i]+hex,token);Assert.Equal(69,token.Length);
            Assert.True(OrganizationSessions.IsPortalBearer(token,role));
            Assert.True(OrganizationSessions.TryPortalBearerDigest(token,role,out var digest));
            Assert.NotNull(digest);Assert.Equal(64,digest.Length);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("KAFE2/organization/portal-bearer/v1\0"+token))),digest);
            Assert.NotEqual(Convert.ToHexString(SHA256.HashData(FixtureBytes)),digest);
            Assert.NotEqual(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token))),digest);
            Assert.True(digests.Add(digest));
            for(int j=0;j<Roles.Length;j++)if(i!=j)
            {
                Assert.False(OrganizationSessions.IsPortalBearer(token,Roles[j]));
                Assert.False(OrganizationSessions.TryPortalBearerDigest(token,Roles[j],out var bad));Assert.Null(bad);
                var relabeled=Prefixes[j]+token[5..];
                Assert.True(OrganizationSessions.TryPortalBearerDigest(relabeled,Roles[j],out var forged));Assert.NotEqual(digest,forged);
            }
            foreach(var bad in Malformed(token))
            {
                Assert.False(OrganizationSessions.IsPortalBearer(bad,role));
                Assert.False(OrganizationSessions.TryPortalBearerDigest(bad,role,out var hash));Assert.Null(hash);
            }
            var generated=Enumerable.Range(0,32).Select(_=>OrganizationPortalBearer.Issue(role)).ToArray();
            Assert.Equal(32,generated.Distinct(StringComparer.Ordinal).Count());Assert.All(generated,t=>Assert.True(OrganizationSessions.IsPortalBearer(t,role)));
        }
        Assert.Throws<ArgumentOutOfRangeException>(()=>OrganizationPortalBearer.Issue((OrganizationPortalRole)99));
        Assert.False(OrganizationSessions.TryPortalBearerDigest(Prefixes[0]+hex,(OrganizationPortalRole)0,out var rejected));Assert.Null(rejected);
        foreach(var n in new[]{0,31,33})Assert.Throws<ArgumentException>(()=>OrganizationPortalBearer.FromRandom(Roles[0],new byte[n]));
    }

    [Fact]
    public async Task ActualRoleWrappersRejectMalformedRawWrongRoleBeforeAnyLookup()
    {
        // No DB object exists. If any invalid input reaches the real SQL path this test fails by exception.
        var sessions=new OrganizationSessions(null!,TimeProvider.System,null!,null!);
        for(int i=0;i<Roles.Length;i++)
        {
            var role=Roles[i];var token=OrganizationPortalBearer.FromRandom(role,FixtureBytes);
            var rejected=Malformed(token).Concat(Roles.Where(r=>r!=role).Select(r=>OrganizationPortalBearer.FromRandom(r,FixtureBytes)));
            foreach(var bad in rejected)
            {
                Assert.Null(await sessions.AuthenticateForPortalAsync(bad,role));
                Assert.Null(await sessions.ListActiveForPortalAsync(bad,role));
                Assert.Null(await sessions.LastSuccessfulLoginForPortalAsync(bad,role));
                Assert.Null(await sessions.RevokeOthersForPortalAsync(bad,role));
                Assert.False(await sessions.RevokeForPortalAsync(bad,role));
                Assert.Null(await sessions.ListPortalRolesAsync(bad,role));
            }
            // Legacy public paths and recovery stay raw-only: no typed token can enter their DB path.
            Assert.Null(await sessions.AuthenticateAsync(token));Assert.Null(await sessions.ListActiveAsync(token));
            Assert.Null(await sessions.LastSuccessfulLoginAsync(token));Assert.Null(await sessions.RevokeOthersAsync(token));
            Assert.False(await sessions.RevokeAsync(token));
            Assert.False(await sessions.RecoverPortalPasswordAsync("SYNTHETIC",token,"123456","Synthetic-password-only",role));
            Assert.Null(await sessions.AuthenticateForPortalAsync(token,(OrganizationPortalRole)0));
            Assert.Null(await sessions.ListActiveForPortalAsync(token,(OrganizationPortalRole)0));
            Assert.Null(await sessions.LastSuccessfulLoginForPortalAsync(token,(OrganizationPortalRole)0));
            Assert.Null(await sessions.RevokeOthersForPortalAsync(token,(OrganizationPortalRole)0));
            Assert.False(await sessions.RevokeForPortalAsync(token,(OrganizationPortalRole)0));
            Assert.Null(await sessions.ListPortalRolesAsync(token,(OrganizationPortalRole)0));
        }
        Assert.Equal(OrganizationSignInOutcome.Invalid,(await sessions.SignInForPortalAsync("SYNTHETIC","test-password","123456",(OrganizationPortalRole)99)).Outcome);
    }

    [Fact]
    public async Task ActualFourWritersRejectLegacyAndCrossRoleBeforeAnyLookup()
    {
        var legacy=Convert.ToHexString(FixtureBytes);var manager=OrganizationPortalBearer.FromRandom(OrganizationPortalRole.Manager,FixtureBytes);
        var marketer=OrganizationPortalBearer.FromRandom(OrganizationPortalRole.Marketer,FixtureBytes);
        var owner=OrganizationPortalBearer.FromRandom(OrganizationPortalRole.Owner,FixtureBytes);
        var time=TimeProvider.System;var id=Guid.NewGuid();var req=Guid.NewGuid();
        var consent=new CafeRegistrationConsentStore(null!,time);var commission=new CommissionScheduleVersionWriter(null!,time);
        var floor=new GlobalOfferFloorStore(null!,time);var pending=new PendingCafeRegistrationWriter(null!,time);
        var cr=new CommissionScheduleWriteRequest(id,req,1,[new(0,null,800)]);
        var pr=new PendingCafeRegistrationRequest(req,id,"Synthetic cafe","Synthetic address",28,50,"synthetic-owner","Synthetic-password-only");
        foreach(var bad in new[]{legacy,manager,owner})
        {
            Assert.Equal(CafeRecruitmentOutcome.Unauthorized,(await consent.RegisterAsync(null!,bad,legacy,id,"Cafe","Address",28,50)).Outcome);
            Assert.Equal(PendingCafeRegistrationOutcome.Unauthorized,(await pending.RegisterAsync(null!,bad,pr)).Outcome);
        }
        foreach(var bad in new[]{legacy,marketer,owner})
        {
            Assert.Equal(CommissionScheduleWriteOutcome.Unauthorized,(await commission.WriteAsync(null!,bad,OrganizationPortalRole.Manager,cr)).Outcome);
            Assert.Equal(FloorWrite.Unauthorized,(await floor.AppendForManagerAsync(null!,bad,req,1,10m)).Status);
        }
        foreach(var bad in new[]{legacy,manager,owner})Assert.Equal(CommissionScheduleWriteOutcome.Unauthorized,(await commission.WriteAsync(null!,bad,OrganizationPortalRole.Marketer,cr)).Outcome);
        // Actual customer and consent credential paths remain raw only: typed token never reaches lookup, even for valid other inputs.
        Assert.Equal(CafeConsentOutcome.Unauthorized,(await consent.IssueAsync(null!,marketer)).Outcome);
        Assert.Equal(CafeRecruitmentOutcome.Invalid,(await consent.RegisterAsync(null!,marketer,marketer,id,"Cafe","Address",28,50)).Outcome);
    }
}
