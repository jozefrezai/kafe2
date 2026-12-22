using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Generate scripts only (never open a SQL connection). An independent reviewed staging
// identity and backup/migration approval are still necessary before running any SQL.
if(args is not ["--offline"]||Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>x.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)||x.StartsWith("ConnectionStrings__",StringComparison.OrdinalIgnoreCase)))
{
    Console.Error.WriteLine("Use --offline in a clean fixture process; no connection settings accepted.");return 2;
}
const string dummy="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1";
using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(dummy).Options);
using var v2=new KafeGrowthDbContext(new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(dummy,x=>x.MigrationsHistoryTable("__GrowthMigrationsHistory","v2")).Options);
using var v3=new KafeRestaurantWebDbContext(new DbContextOptionsBuilder<KafeRestaurantWebDbContext>().UseSqlServer(dummy,x=>x.MigrationsHistoryTable("__KafeV3WebMigrationsHistory","dbo")).Options);
foreach(var (name,db,history) in new (string,DbContext,string)[]{("V1",v1,"__EFMigrationsHistory"),("V2",v2,"__GrowthMigrationsHistory"),("V3",v3,"__KafeV3WebMigrationsHistory")})
{
    var ids=db.Database.GetMigrations().ToArray();
    if(ids.Length==0)throw new InvalidOperationException(name+" has no migrations.");
    var script=db.GetService<IMigrator>().GenerateScript(Migration.InitialDatabase,null,MigrationsSqlGenerationOptions.Idempotent);
    if(!script.Contains(history,StringComparison.Ordinal)||ids.Any(id=>!script.Contains(id,StringComparison.Ordinal)))
        throw new InvalidOperationException(name+" incomplete migration/history markers.");
    if(Regex.IsMatch(script,@"\b(?:CREATE|ALTER|DROP)\s+DATABASE\b|(?:^|\n)\s*USE\s+|(?:^|\n)\s*:CONNECT\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        throw new InvalidOperationException(name+" database-level action detected. Stop; review before hosted use.");
    if(script.Contains("OfflineOnly",StringComparison.OrdinalIgnoreCase)||script.Contains("offline.invalid",StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException(name+" connection-dependent target found in generated script.");
    // Record a content digest only. No script is sent to a database or automatically executed.
    var bytes=Encoding.UTF8.GetBytes(script);
    Console.WriteLine($"PASS {name}: {ids.Length} migrations, {bytes.Length} bytes, SHA256={Convert.ToHexString(SHA256.HashData(bytes))}; no database-level commands found.");
}
Console.WriteLine("PASS all three schema scripts generated offline. No real migration or SQL connection tested.");return 0;
