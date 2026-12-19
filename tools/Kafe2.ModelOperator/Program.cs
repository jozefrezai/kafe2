using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

if(Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR")!="1" || args.Length!=1)
    return 2;
try
{
    var cs=new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_SQL")??"");
    var local=cs.DataSource.StartsWith("(localdb)",StringComparison.OrdinalIgnoreCase);
    if(!cs.IntegratedSecurity || string.IsNullOrWhiteSpace(cs.InitialCatalog) || cs.AttachDBFilename.Length!=0 ||
        (local ? (!cs.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(cs.InitialCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z") ||
                cs.InitialCatalog!=Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_FIXTURE"))
            : cs.TrustServerCertificate || cs.Encrypt==SqlConnectionEncryptOption.Optional))
        return 2;
    var vaultCert=Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_VAULT_PFX")??"";
    var authorityCert=Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_VERIFIER_CERT")??"";
    using var encryption=X509CertificateLoader.LoadPkcs12FromFile(vaultCert,
        Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_VAULT_PASSWORD"),X509KeyStorageFlags.EphemeralKeySet);
    using var authority=X509CertificateLoader.LoadCertificateFromFile(authorityCert);
    if(encryption.GetCertHashString()==authority.GetCertHashString() ||
        DateTime.UtcNow<authority.NotBefore.ToUniversalTime() || DateTime.UtcNow>=authority.NotAfter.ToUniversalTime())return 2;
    if(!string.Equals(authority.GetCertHashString(HashAlgorithmName.SHA256),Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_VERIFIER_SHA256"),StringComparison.OrdinalIgnoreCase))return 2;
    using var signer=authority.GetRSAPublicKey();
    var ring=RestaurantModelCredentialVault.ConfigureKeyRing(Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_KEY_RING"),encryption);
    if(ring is null || signer is null || signer.KeySize<2048) return 2;
    var input=Console.ReadLine();
    if(input is not {Length:>0 and <=16384}) return 2;
    var opts=new JsonSerializerOptions{PropertyNameCaseInsensitive=true,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    var request=JsonSerializer.Deserialize<OperatorRequest>(input,opts);
    if(request is null) return 2;
    await using var db=new KafeRestaurantWebDbContext(new DbContextOptionsBuilder<KafeRestaurantWebDbContext>()
        .UseSqlServer(cs.ConnectionString).Options);
    if(local)
    {
        if(!Guid.TryParseExact(Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_FIXTURE_MARKER"),"D",out var marker))
            return 2;
        var authorized=(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ModelOperatorDisposableFixture WHERE Id={marker}
            """).ToListAsync()).Single();
        if(authorized!=1)return 2;
    }

    var flow=new ModelOperatorEnrollment(db,new(ring),signer,TimeProvider.System);
    if(args[0]=="stage")
    {
        if(request.Draft is null || request.Prompt is null || !Console.IsInputRedirected)return 2;
        var line=Console.ReadLine();
        if(line is not {Length:>0 and <=2048})return 2;
        byte[] token=new UTF8Encoding(false,true).GetBytes(line);
        try{
            var id=await flow.StageAsync(request.Draft,request.ExpectedRevision,request.Prompt,token);
            if(id is null)return 3;
            Console.WriteLine(JsonSerializer.Serialize(new{revisionId=id,status="LIVE_UNVERIFIED"}));
            return 0;
        }finally{CryptographicOperations.ZeroMemory(token);}
    }
    var provider=(RestaurantModelProvider)request.Provider;
    var purpose=(RestaurantModelPurpose)request.Purpose;
    var state=await flow.ReadAsync(request.Branch,purpose,provider);
    if(state is null || request.RevisionId!=state.Id)return 3;
    if(args[0]=="status")
    {
        if(state.State==1)
        {
            Console.WriteLine("{\"status\":\"LIVE_UNVERIFIED\",\"transportEnabled\":false}");
            return 0;
        }
        var allowed=await new RestaurantOperationalRouteStore(db,TimeProvider.System).ResolveAsync(request.Branch,purpose,true,true);
        var selected=allowed.SingleOrDefault(x=>x.Verification.ProviderRevisionId==state.Id);
        if(selected?.Slot is not { } slot || new RestaurantModelCredentialVault(ring)
            .Resolve(selected.Verification,slot,selected.Envelope) is null)return 3;
        Console.WriteLine("{\"status\":\"VERIFIED_BY_OPERATOR\",\"protectedCredentialRoundTrip\":true,\"transportEnabled\":false}");
        return 0;
    }

    if(args[0]=="challenge")
    {
        var bytes=ModelOperatorEnrollment.Challenge(state,request.ConfirmedUtc,request.ValidUntilUtc);
        if(bytes is null)return 3;
        Console.WriteLine(Convert.ToBase64String(bytes));
        return 0;
    }
    if(args[0]=="approve")
    {
        var id=await flow.ApproveAsync(request.Branch,purpose,provider,state.Id,
            new(request.ConfirmedUtc,request.ValidUntilUtc,request.Signature??""));
        if(id is null)return 3;
        Console.WriteLine(JsonSerializer.Serialize(new{revisionId=id,status="VERIFIED_BY_OPERATOR",transportEnabled=false}));
        return 0;
    }
    if(args[0]=="rehearse")
    {
        var route=RestaurantModelRoutingCatalog.Plan(state.Draft);
        if(state.State!=1 || route is null || provider!=RestaurantModelProvider.OpenAi)return 3;
        using var wire=new RestaurantModelFixtureHandler([new(route.Address,200,"application/json",
            Encoding.UTF8.GetBytes("""{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"fixture only"}}],"usage":{"total_tokens":2}}"""),TimeSpan.Zero)]);
        var result=await RestaurantModelHttpRehearsal.RunAsync(wire,route,state.Draft.BranchId,purpose,state.Draft.PromptRevisionId,
            state.Prompt,"fixture",1,2,TimeSpan.FromSeconds(1));
        if(result.State!=RestaurantTextEnvelopeState.Text)return 3;
        Console.WriteLine("{\"status\":\"LIVE_UNVERIFIED\",\"rehearsal\":true,\"transportEnabled\":false}");
        return 0;
    }
    return 2;
}
catch(Exception e) when (e is ArgumentException or IOException or InvalidOperationException or CryptographicException or JsonException or SqlException or FormatException)
{
    if(Environment.GetEnvironmentVariable("KAFE2_MODEL_OPERATOR_FIXTURE_MARKER") is not null) Console.Error.WriteLine(e.GetType().Name + (e is SqlException se ? ":" + se.Number : ""));
    Console.Error.WriteLine("Operator request rejected; no credentials printed.");
    return 3;
}

internal sealed record OperatorRequest(RestaurantModelRouteDraft? Draft=null,string? Prompt=null,int ExpectedRevision=0,
    Guid Branch=default,int Purpose=0,int Provider=0,Guid RevisionId=default,DateTimeOffset ConfirmedUtc=default,
    DateTimeOffset ValidUntilUtc=default,string? Signature=null);
