using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

internal sealed class Phase10AuthorizedClientProfile(string database,int port,Guid marker,X509Certificate2 certificate,DateTimeOffset? visitTime,bool localBrowserReview):IDisposable
{
    internal static Phase10AuthorizedClientProfile? FromEnvironment(IWebHostEnvironment host,
        Func<string,string?> get,bool sandbox)
    {
        var requested=get("KAFE2_AUTHORIZED_CLIENT_ACCEPTANCE");
        if(requested is null && !host.IsEnvironment("AuthorizedClientAcceptance")) return null;
        if(!OperatingSystem.IsWindows() || requested!="1" || !host.IsEnvironment("AuthorizedClientAcceptance") ||
            sandbox || get("KAFE2_PHASE10_WEB_ACCEPTANCE") is not null ||
            get("KAFE2_AUTHORIZED_CLIENT_DATABASE") is not { } db ||
            !Regex.IsMatch(db,@"\AKafe2_Demo_[a-f0-9]{12}\z",RegexOptions.CultureInvariant) ||
            get("KAFE2_V3_WEB_LOCALDB")!=db || !Guid.TryParseExact(get("KAFE2_AUTHORIZED_CLIENT_MARKER"),"D",out var marker) || marker==Guid.Empty ||
            !int.TryParse(get("KAFE2_AUTHORIZED_CLIENT_PORT"),out var port) || port is <5220 or >5239 ||
            get("KAFE2_AUTHORIZED_CLIENT_CERTIFICATE") is not {Length:>0} pfx || !Path.IsPathFullyQualified(pfx) ||
            get("KAFE2_AUTHORIZED_CLIENT_CERT_PASSWORD") is not {Length:>=16} password ||
            get("KAFE2_AUTHORIZED_CLIENT_CERT_SHA256") is not {Length:64} fingerprint || !fingerprint.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Authorized-client acceptance requires a distinct isolated database and pinned TLS settings.");
        DateTimeOffset? visitTime=null;
        if(get("KAFE2_AUTHORIZED_CLIENT_VISIT_TIME") is { } time)
        {
            var now=TimeProvider.System.GetUtcNow();
            if(!DateTimeOffset.TryParseExact(time,"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var instant) ||
                instant.Offset!=TimeSpan.Zero || instant<now.AddMinutes(-5) || instant>now.AddDays(8))
                throw new InvalidOperationException("Invalid isolated fixture arrival instant.");
            visitTime=instant;
        }
        var cert=X509CertificateLoader.LoadPkcs12FromFile(pfx,password,X509KeyStorageFlags.UserKeySet);
        try
        {
            var now=DateTime.UtcNow;
            if(!cert.HasPrivateKey || cert.NotBefore.ToUniversalTime()>now || cert.NotAfter.ToUniversalTime()<=now ||
                !CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256),Convert.FromHexString(fingerprint)))
                throw new InvalidOperationException("Authorized-client acceptance requires the configured current TLS certificate.");
            var localBrowserReview=get("KAFE2_UI13_LOCAL_BROWSER_REVIEW")=="1" &&
                get("KAFE2_UI13_ROLE_BROWSER")=="1" && cert.GetNameInfo(X509NameType.DnsName,false)=="localhost";
            return new(db,port,marker,cert,visitTime,localBrowserReview);
        }
        catch {cert.Dispose();throw;}
    }

    internal void Register(WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port,l=>l.UseHttps(certificate)));
        builder.Services.AddSingleton(TimeProvider.System);
        var cs=new SqlConnectionStringBuilder
        {
            DataSource=@"(localdb)\MSSQLLocalDB", InitialCatalog=database,
            IntegratedSecurity=true, TrustServerCertificate=true, ConnectTimeout=5
        };
        try
        {
            using var sql=new SqlConnection(cs.ConnectionString);
            sql.Open();
            using var witness=sql.CreateCommand();
            witness.CommandTimeout=5;
            witness.CommandText="SELECT CASE WHEN COUNT(*)=1 AND SUM(CASE WHEN DeploymentId=@marker THEN 1 ELSE 0 END)=1 THEN 1 ELSE 0 END FROM dbo.AuthorizedClientAcceptanceMarker";
            witness.Parameters.AddWithValue("@marker",marker);
            if(witness.ExecuteScalar() is not 1)
                throw new InvalidOperationException("The private API requires its independent synthetic database marker.");
        }
        catch(SqlException)
        {
            throw new InvalidOperationException("The private API could not verify its independent synthetic database marker.");
        }
        // Independent, process-scoped keys for the guarded synthetic HTTPS fixture only.
        // Restart intentionally fails closed for previous fixture visit codes.
        builder.Services.AddSingleton(new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32)));
        builder.Services.AddSingleton(new PreviewVisitCodeDeriver(RandomNumberGenerator.GetBytes(32)));
        builder.Services.AddSingleton<RestaurantPrivateV1.PreviewTransferKey>();
        var protection=new EphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IDataProtectionProvider>(protection);
        builder.Services.AddScoped<OrganizationSessions>(p=>new(p.GetRequiredService<KafeDbContext>(),
            TimeProvider.System,protection,new PasswordHasher<KafeUser>()));
        if(visitTime is { } instant) builder.Services.AddSingleton(new FixtureArrivalClock(instant));
        builder.Services.AddDbContext<KafeDbContext>(o=>o.UseSqlServer(cs.ConnectionString));
        builder.Services.AddDbContext<KafeRestaurantWebDbContext>(o=>o.UseSqlServer(cs.ConnectionString));
        builder.Services.AddScoped<WebLocationConsentWriter>(p=>new(
            p.GetRequiredService<KafeRestaurantWebDbContext>(),TimeProvider.System,2));
    }

    internal bool IsExpectedRequest(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } remote && IPAddress.Loopback.Equals(remote) &&
        http.Request.IsHttps && http.Request.Host.Value==(localBrowserReview?$"localhost:{port}":$"127.0.0.1:{port}");

    internal sealed class FixtureArrivalClock(DateTimeOffset now):TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>now;
    }

    public void Dispose()=>certificate.Dispose();
}
