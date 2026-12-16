using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kafe2.Infrastructure.RestaurantWeb;

// V3 is explicitly additive. The V1 context still owns seats, capacity, bookings and money.
public sealed class KafeRestaurantWebDbContext(DbContextOptions<KafeRestaurantWebDbContext> options) : DbContext(options);

public sealed class KafeRestaurantWebDesignFactory : IDesignTimeDbContextFactory<KafeRestaurantWebDbContext>
{
    public KafeRestaurantWebDbContext CreateDbContext(string[] args)
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB");
        if(!OperatingSystem.IsWindows()||name is null||!Regex.IsMatch(name,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("V3 design-time work requires an explicitly named Windows LocalDB test clone.");
        var cs=new SqlConnectionStringBuilder
        {
            DataSource=@"(localdb)\MSSQLLocalDB", InitialCatalog=name, IntegratedSecurity=true,
            TrustServerCertificate=true, ConnectTimeout=10
        };
        return new(new DbContextOptionsBuilder<KafeRestaurantWebDbContext>()
            .UseSqlServer(cs.ConnectionString,x=>x.MigrationsHistoryTable("__KafeV3WebMigrationsHistory","dbo")).Options);
    }
}
