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
                !string.Equals(sql.UserID,user,StringComparison.Ordinal)||sql.Password.Length is <12 or >128||
                sql.IntegratedSecurity||sql.TrustServerCertificate||sql.PersistSecurityInfo||!sql.ShouldSerialize("Encrypt")||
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
    internal async Task<string?> VerifyAsync(CancellationToken cancellationToken=default)
    {
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var probe=new SqlConnectionStringBuilder(_connection){Pooling=false,ConnectTimeout=8,ConnectRetryCount=0};
            await using var connection=new SqlConnection(probe.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            await using(var cmd=connection.CreateCommand())
            {
                cmd.CommandTimeout=5;
                cmd.CommandText="SELECT DB_NAME(), ORIGINAL_LOGIN(), IS_MEMBER('db_owner'), IS_MEMBER('db_ddladmin'), IS_MEMBER('db_securityadmin'), HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL'), HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE'), HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','ALTER ANY SCHEMA'), HAS_PERMS_BY_NAME('dbo.Branches','OBJECT','SELECT'), HAS_PERMS_BY_NAME('dbo.Branches','OBJECT','INSERT'), HAS_PERMS_BY_NAME('dbo.Branches','OBJECT','UPDATE'), HAS_PERMS_BY_NAME('dbo.AspNetUsers','OBJECT','INSERT'), HAS_PERMS_BY_NAME('dbo.AspNetUsers','OBJECT','UPDATE');";
                await using var row=await cmd.ExecuteReaderAsync(timeout.Token);
                if(!await row.ReadAsync(timeout.Token)||row.IsDBNull(0)||row.IsDBNull(1)||
                    !string.Equals(row.GetString(0),_catalog,StringComparison.OrdinalIgnoreCase)||
                    !string.Equals(row.GetString(1),_runtimeUser,StringComparison.OrdinalIgnoreCase))return null;
                for(var i=2;i<8;i++)if(row.IsDBNull(i)||row.GetInt32(i)!=0)return null;
                for(var i=8;i<row.FieldCount;i++)if(row.IsDBNull(i)||row.GetInt32(i)!=1)return null;
            }
            await using(var cmd=connection.CreateCommand())
            {
                cmd.CommandTimeout=5;
                cmd.CommandText="SELECT TOP (2) DeploymentId,SchemaVersion,SyntheticOnly,OutboundIntegrationsEnabled FROM dbo.Kafe2StageMarker;";
                await using var row=await cmd.ExecuteReaderAsync(timeout.Token);
                if(!await row.ReadAsync(timeout.Token)||row.IsDBNull(0)||row.IsDBNull(1)||row.IsDBNull(2)||row.IsDBNull(3)||
                    row.GetGuid(0)!=_deployment||row.GetInt32(1)!=3||!row.GetBoolean(2)||row.GetBoolean(3)||
                    await row.ReadAsync(timeout.Token))return null;
            }
            // No altered or incomplete migration history may activate the staging portals.
            const string offline="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true";
            using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(offline).Options);
            using var v2=new KafeGrowthDbContext(new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(offline,x=>x.MigrationsHistoryTable("__GrowthMigrationsHistory","v2")).Options);
            using var v3=new KafeRestaurantWebDbContext(new DbContextOptionsBuilder<KafeRestaurantWebDbContext>().UseSqlServer(offline,x=>x.MigrationsHistoryTable("__KafeV3WebMigrationsHistory","dbo")).Options);
            foreach(var (sql,db) in new (string,DbContext)[]{("SELECT MigrationId FROM dbo.__EFMigrationsHistory;",v1),
                ("SELECT MigrationId FROM v2.__GrowthMigrationsHistory;",v2),("SELECT MigrationId FROM dbo.__KafeV3WebMigrationsHistory;",v3)})
            {
                await using var cmd=connection.CreateCommand();cmd.CommandTimeout=5;cmd.CommandText=sql;
                await using var row=await cmd.ExecuteReaderAsync(timeout.Token);var ids=new List<string>();
                while(await row.ReadAsync(timeout.Token)){if(row.IsDBNull(0)||ids.Count>=256)return null;ids.Add(row.GetString(0));}
                if(!ids.Order(StringComparer.Ordinal).SequenceEqual(db.Database.GetMigrations().Order(StringComparer.Ordinal)))return null;
            }
            await using(var cmd=connection.CreateCommand())
            {
                cmd.CommandTimeout=5;
                // Reject even historical live-enabled/provider-secret metadata on synthetic staging.
                cmd.CommandText="SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.IntegrationRevisions WHERE (EnvironmentName='Live' AND Enabled=1) OR SecretReference IS NOT NULL) THEN 1 ELSE 0 END AS int);";
                if(await cmd.ExecuteScalarAsync(timeout.Token) is not int unsafeSettings||unsafeSettings!=0)return null;
            }
            return _connection;
        }
        catch(SqlException){return null;}
        catch(OperationCanceledException){return null;}
        catch(InvalidOperationException){return null;}
        catch(InvalidCastException){return null;}
    }
}
