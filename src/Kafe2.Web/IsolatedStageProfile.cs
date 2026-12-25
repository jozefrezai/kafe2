using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Separate synthetic staging package; never accepts the public preview host or its former unverified catalog.</summary>
public sealed class IsolatedStageProfile
{
    public const string MarkerFile="Kafe2.IsolatedStaging";
    public const string MarkerValue="isolated-staging-v1";
    public const string SiteHost="kafe2-test.runasp.net";
    private const string SiteOrigin="https://"+SiteHost;
    private readonly string _connection;
    private readonly string _catalog;
    private readonly string _runtimeUser;
    private readonly Guid _deployment;
    private IsolatedStageProfile(string connection,string catalog,string runtimeUser,Guid deployment)
        => (_connection,_catalog,_runtimeUser,_deployment)=(connection,catalog,runtimeUser,deployment);

    public static bool IsExpectedRequest(HttpContext http)
        => http.Request.IsHttps && (http.Request.Host.Port is null or 443) &&
            string.Equals(http.Request.Host.Host,SiteHost,StringComparison.OrdinalIgnoreCase) &&
            (HttpMethods.IsGet(http.Request.Method)||HttpMethods.IsHead(http.Request.Method)||
             (http.Request.Headers.Origin.Count==1&&string.Equals(http.Request.Headers.Origin[0],SiteOrigin,StringComparison.Ordinal)));

    public static IsolatedStageProfile? TryRead(IConfiguration config)
    {
        var catalog=config["IsolatedStage:ExpectedCatalog"];
        var user=config["IsolatedStage:RuntimeUser"];
        var connection=config.GetConnectionString("NormalPortal");
        if(config["IsolatedStage:Enabled"]!="verified-synthetic-stage-v1"||config["NormalPortal:Enabled"]!="true"||
            catalog is null||!Regex.IsMatch(catalog,@"\Adb[0-9]{3,12}\z",RegexOptions.CultureInvariant)||catalog=="db88244"||
            user is null||!Regex.IsMatch(user,@"\A"+Regex.Escape(catalog)+@"[A-Za-z0-9_-]{1,48}\z",RegexOptions.CultureInvariant)||
            !Guid.TryParseExact(config["IsolatedStage:DeploymentId"],"D",out var deployment)||deployment==Guid.Empty||
            string.IsNullOrWhiteSpace(connection)||connection.Length>4096)return null;
        try
        {
            var sql=new SqlConnectionStringBuilder(connection);
            var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Data Source","Initial Catalog","User ID","Password","Encrypt",
                "Trust Server Certificate","Persist Security Info","Integrated Security","Connect Timeout","Pooling","Multiple Active Result Sets","Max Pool Size"};
            if(!sql.Keys.Cast<string>().Where(sql.ShouldSerialize).All(allowed.Contains)||
                !string.Equals(sql.DataSource,catalog+".databaseasp.net",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(sql.InitialCatalog,catalog,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(sql.UserID,user,StringComparison.Ordinal)||sql.Password.Length is <24 or >128||sql.Password.Any(char.IsControl)||
                sql.IntegratedSecurity||sql.TrustServerCertificate||sql.PersistSecurityInfo||sql.MultipleActiveResultSets||!sql.ShouldSerialize("Encrypt")||
                (!sql.Encrypt.Equals(SqlConnectionEncryptOption.Mandatory)&&!sql.Encrypt.Equals(SqlConnectionEncryptOption.Strict)))return null;
            // Normalize the staged runtime connection to a bounded, non-retrying connection policy.
            sql.MaxPoolSize=Math.Min(sql.MaxPoolSize,20);sql.ConnectTimeout=Math.Clamp(sql.ConnectTimeout,1,15);sql.ConnectRetryCount=0;
            return new(sql.ConnectionString,catalog,user,deployment);
        }
        catch(ArgumentException){return null;}
        catch(FormatException){return null;}
    }

    // Only read metadata using the exact restricted runtime connection. The stage marker must be
    // provisioned separately after review, migration and synthetic data seeding. Never auto-migrate.
    internal async Task<string?> VerifyAsync(StageInitialOrganizationActivation.Verified activation,CancellationToken cancellationToken=default)
    {
        if(!activation.Actual||!activation.IsFresh(DateTimeOffset.UtcNow))return null;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            var probe=new SqlConnectionStringBuilder(_connection){Pooling=false,ConnectTimeout=8,ConnectRetryCount=0,MultipleActiveResultSets=false};
            await using var connection=new SqlConnection(probe.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            return await StageInitialOrganizationRuntimeRead.VerifyAsync(connection,activation,timeout.Token)?_connection:null;
        }
        catch(SqlException){return null;}
        catch(OperationCanceledException){return null;}
        catch(InvalidOperationException){return null;}
        catch(InvalidCastException){return null;}
        catch(ArgumentException){return null;}
        catch(System.Data.SqlTypes.SqlNullValueException){return null;}
        catch(FormatException){return null;}
        catch(OverflowException){return null;}
        catch(IndexOutOfRangeException){return null;}
    }
}
