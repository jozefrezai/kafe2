using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Kafe2.Infrastructure.Growth;

/// <summary>Allows the no-payment proof writers only in the dedicated test database, or an exact explicitly enabled loopback fixture.</summary>
public static class SponsoredTestCatalog
{
    private const string DemoPattern=@"\AKafe2_Demo_[a-f0-9]{12}\z";
    public static bool WebFixture(string? catalog)=>OperatingSystem.IsWindows()&&catalog is not null&&
        Regex.IsMatch(catalog,DemoPattern,RegexOptions.CultureInvariant)&&
        StringComparer.Ordinal.Equals(catalog,Environment.GetEnvironmentVariable("KAFE2_SPONSORED_WEB_FIXTURE"))&&
        StringComparer.Ordinal.Equals(catalog,Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX"))&&
        Environment.GetEnvironmentVariable("KAFE2_WEB_GROWTH_PREVIEW")=="isolated";

    public static bool AllowsFixtureConnection(KafeGrowthDbContext db)=>
        Microsoft.EntityFrameworkCore.SqlServerDatabaseFacadeExtensions.IsSqlServer(db.Database)&&
        Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetDbConnection(db.Database) is SqlConnection c&&
        Allows(c)&&WebFixture(new SqlConnectionStringBuilder(c.ConnectionString).InitialCatalog);

    internal static bool Allows(SqlConnection c)
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("KAFE2_TEST_SPONSORED")!="isolated")return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&(Regex.IsMatch(x.InitialCatalog,@"\AKafe2_Test_Phase01_[a-f0-9]{12}\z")||WebFixture(x.InitialCatalog));
    }
}