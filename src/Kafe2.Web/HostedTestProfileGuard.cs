using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;

namespace Kafe2.Web;

/// <summary>Unwired safety check for a future member-only hosted demo. This class never opens a connection.</summary>
public static class HostedTestProfileGuard
{
    public const string SiteHost = "kafe2.runasp.net";
    public const string SiteOrigin = "https://" + SiteHost;
    public const string DatabaseHost = "db88244.databaseasp.net";
    public const string DatabaseCatalog = "db88244";
    public const int RequiredSchema = 3;

    // Restrict explicit keys so failover, local attachment, aliases in other fields, certificate overrides,
    // integrated auth and credential persistence cannot alter the approved target or TLS policy.
    private static readonly HashSet<string> AllowedSqlKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Data Source", "Initial Catalog", "User ID", "Password", "Encrypt",
        "Trust Server Certificate", "Persist Security Info", "Integrated Security",
        "Connect Timeout", "Pooling", "Max Pool Size"
    };

    // This verifies bootstrap prerequisites only. It is not authentication or proof of the SQL user's grants.
    public static bool CanBootstrap(string? enabled, string? sqlConnection, string? appUser, string? migrationUser)
    {
        if (!string.Equals(enabled,"isolated-hosted-test",StringComparison.Ordinal) ||
            !PrincipalName(appUser) || !PrincipalName(migrationUser) ||
            string.Equals(appUser,migrationUser,StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(sqlConnection) || sqlConnection.Length>4096)
            return false;
        try
        {
            var sql=new SqlConnectionStringBuilder(sqlConnection);
            return sql.Keys.Cast<string>().Where(sql.ShouldSerialize).All(AllowedSqlKeys.Contains) &&
                string.Equals(sql.DataSource,DatabaseHost,StringComparison.OrdinalIgnoreCase) &&
                string.Equals(sql.InitialCatalog,DatabaseCatalog,StringComparison.OrdinalIgnoreCase) &&
                string.Equals(sql.UserID,appUser,StringComparison.Ordinal) && sql.Password.Length is >=12 and <=sbyte.MaxValue &&
                !sql.IntegratedSecurity && !sql.TrustServerCertificate && !sql.PersistSecurityInfo &&
                sql.ShouldSerialize("Encrypt") &&
                (sql.Encrypt.Equals(SqlConnectionEncryptOption.Mandatory) ||
                 sql.Encrypt.Equals(SqlConnectionEncryptOption.Strict));
        }
        catch(ArgumentException) { return false; }
        catch(FormatException) { return false; }
    }

    // Only call after a trusted IIS integration has supplied Request.Scheme.
    // Forwarded/client headers are deliberately never interpreted by this guard.
    public static bool IsExpectedRequest(HttpContext http)
    {
        var request=http.Request;
        if(!request.IsHttps || (request.Host.Port is not null and not 443) ||
            !string.Equals(request.Host.Host,SiteHost,StringComparison.OrdinalIgnoreCase))
            return false;
        if(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) return true;
        var origin=request.Headers.Origin;
        return origin.Count==1 && string.Equals(origin[0],SiteOrigin,StringComparison.Ordinal);
    }

    // Observations must come from the dedicated database on the validated connection, not an HTTP/client payload.
    public static bool HasExpectedSchema(HostedTestSchemaEvidence row,Guid expectedDeployment)
        => expectedDeployment!=Guid.Empty && row.DeploymentId==expectedDeployment &&
           string.Equals(row.Catalog,DatabaseCatalog,StringComparison.OrdinalIgnoreCase) &&
           row.MarkerRows==1 && row.SchemaVersion==RequiredSchema &&
           row.V1HistoryVerified && row.V2HistoryVerified && row.V3HistoryVerified &&
           row.SyntheticOnly && !row.OutboundIntegrationsEnabled;

    private static bool PrincipalName(string? name)
        => name is {Length:>=3 and <=64} &&
           name.All(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '-') &&
           !name.Equals("sa",StringComparison.OrdinalIgnoreCase) &&
           !name.Equals(DatabaseCatalog,StringComparison.OrdinalIgnoreCase);
}

public readonly record struct HostedTestSchemaEvidence(Guid DeploymentId,string? Catalog,int MarkerRows,int SchemaVersion,
    bool V1HistoryVerified,bool V2HistoryVerified,bool V3HistoryVerified,bool SyntheticOnly,bool OutboundIntegrationsEnabled);
