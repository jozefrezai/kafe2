using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

// Generate scripts only (never open a SQL connection). An independent reviewed staging
// identity and backup/migration approval are still necessary before running any SQL.
string? export=args is ["--export-offline",var requested]?requested:null;
if((args is not ["--offline"]&&export is null)||Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>
    x.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)||x.StartsWith("ConnectionStrings__",StringComparison.OrdinalIgnoreCase)||
    x.StartsWith("ConnectionStrings:",StringComparison.OrdinalIgnoreCase)||x.StartsWith("NormalPortal__",StringComparison.OrdinalIgnoreCase)||
    x.StartsWith("IsolatedStage__",StringComparison.OrdinalIgnoreCase)))
{
    Console.Error.WriteLine("Use --offline or --export-offline artifacts/stage-migrations-<hex> in a clean fixture process; no connection settings accepted.");return 2;
}
if(export is not null&&(!Regex.IsMatch(export,@"\Aartifacts/stage-migrations-[a-f0-9]{8,16}\z",RegexOptions.CultureInvariant)||
    Directory.Exists(export)||File.Exists(export)))
{
    Console.Error.WriteLine("Require a fresh dedicated relative artifacts/stage-migrations-<hex> directory.");return 3;
}
const string dummy="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1";
using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(dummy).Options);
using var v2=new KafeGrowthDbContext(new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(dummy,x=>x.MigrationsHistoryTable("__GrowthMigrationsHistory","v2")).Options);
using var v3=new KafeRestaurantWebDbContext(new DbContextOptionsBuilder<KafeRestaurantWebDbContext>().UseSqlServer(dummy,x=>x.MigrationsHistoryTable("__KafeV3WebMigrationsHistory","dbo")).Options);
var entries=new List<(string Filename,byte[] Bytes,string[] Migrations,string History,int[] DropTableLines,int[] DropColumnLines,int[] DeleteLines,int[] TruncateLines)>();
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
    // Heuristic review line inventory, not SQL parsing or migration permission to execute.
    var lines=script.Split('\n');
    int[] Find(string expression)=>lines.Select((line,index)=>(line,index)).Where(x=>Regex.IsMatch(x.line,expression,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).Select(x=>x.index+1).ToArray();
    var bytes=Encoding.UTF8.GetBytes(script);
    entries.Add(($"{entries.Count+1:D2}-{name}.sql",bytes,ids,history,Find(@"\bDROP\s+TABLE\b"),Find(@"\bDROP\s+COLUMN\b"),Find(@"\bDELETE\s+FROM\b"),Find(@"\bTRUNCATE\s+TABLE\b")));
    Console.WriteLine($"PASS {name}: {ids.Length} migrations, {bytes.Length} bytes, SHA256={Convert.ToHexString(SHA256.HashData(bytes))}; no database-level commands found.");
}
if(export is not null)
{
    var parent=Path.GetFullPath("artifacts");Directory.CreateDirectory(parent);
    if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Artifacts parent must not be a symbolic link.");
    var final=Path.GetFullPath(export);var temp=Path.Combine(parent,".stage-migrations-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temp);
    try
    {
        foreach(var e in entries)File.WriteAllBytes(Path.Combine(temp,e.Filename),e.Bytes);
        var manifest=new{status="OFFLINE REVIEW ONLY - DO NOT EXECUTE WITHOUT VERIFIED STAGING IDENTITY/BACKUP/APPROVAL",infrastructureSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(KafeDbContext).Assembly.Location))),
            schemaOrder=entries.Select(e=>new{file=e.Filename,bytes=e.Bytes.Length,sha256=Convert.ToHexString(SHA256.HashData(e.Bytes)),history=e.History,migrations=e.Migrations,
                heuristicReviewLines=new{dropTable=e.DropTableLines,dropColumn=e.DropColumnLines,deleteFrom=e.DeleteLines,truncateTable=e.TruncateLines}}).ToArray()};
        File.WriteAllText(Path.Combine(temp,"review-manifest.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false));
        Directory.Move(temp,final);
        Console.WriteLine("PASS exported three offline SQL scripts and review manifest. No execution: "+export);
    }
    finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
}
Console.WriteLine("PASS all three schema scripts generated offline. No real migration or SQL connection tested.");return 0;
