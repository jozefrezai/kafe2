using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;

namespace Kafe2.Infrastructure;

// Inactive staging policy only. Does not register services, open SQL or grant access.
// Request scheme/authority must come from trusted hosting, never raw forwarding headers.
internal static class StageIsolationGuard
{
    private const string Authority = "kafe2-test.runasp.net";
    private const string Origin = "https://" + Authority;
    private const string SqlHost = "db89674.databaseasp.net";
    private const string Catalog = "db89674";

    internal static bool AllowsRequest(HttpRequest request)
    {
        var host = request.Host.Value;
        if (!request.IsHttps ||
            !(string.Equals(host, Authority, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(host, Authority + ":443", StringComparison.OrdinalIgnoreCase)))
            return false;

        var origin = request.Headers.Origin;
        if (origin.Count == 0)
            return HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        return origin.Count == 1 && string.Equals(origin[0], Origin, StringComparison.Ordinal);
    }

    // Check effective SQL target and TLS policy only. Identity and grants are separate.
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Data Source", "Initial Catalog", "Encrypt", "Trust Server Certificate", "TrustServerCertificate",
        "User ID", "Password", "Connect Timeout", "Pooling", "Max Pool Size"
    };

    internal static bool AllowsSqlTarget(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration) || configuration.Length > 4096) return false;
        try
        {
            var sql = new SqlConnectionStringBuilder(configuration);
            return sql.Keys.Cast<string>().Where(sql.ShouldSerialize).All(AllowedKeys.Contains)
                && string.Equals(sql.DataSource, SqlHost, StringComparison.OrdinalIgnoreCase)
                && string.Equals(sql.InitialCatalog, Catalog, StringComparison.OrdinalIgnoreCase)
                && sql.ShouldSerialize("Encrypt") && !sql.TrustServerCertificate
                && (sql.Encrypt.Equals(SqlConnectionEncryptOption.Mandatory) ||
                    sql.Encrypt.Equals(SqlConnectionEncryptOption.Strict));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }
}
