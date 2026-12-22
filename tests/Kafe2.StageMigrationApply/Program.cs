using Microsoft.Data.SqlClient;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Deliberately separate, explicitly authorized migration entrypoint for ONE NEW synthetic
// database only. Never called by the website, never auto-retries, never creates/drops a database.
// This program does not provision users, the synthetic marker, seed records or enable portals.
if(args is ["--self-test"])return SelfTest();
if(args is not [var action,var dir] || action is not ("--validate-plan" or "--preflight" or "--apply-reviewed")||
    !Regex.IsMatch(dir,@"\Aartifacts/stage-migrations-fixed-[a-f0-9]{8,16}\z",RegexOptions.CultureInvariant))return 2;
IReadOnlyList<Batch> batches;
try { batches=ReadPlan(dir); }
catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException)
{Console.Error.WriteLine("STOP: exact reviewed migration artifacts not validated; no SQL connection attempted.");return 3;}
Console.WriteLine("PASS immutable corrected plan: 73 batches / 70 migrations; no SQL yet.");
if(action=="--validate-plan")return 0;
var approved=Environment.GetEnvironmentVariable("KAFE2_STAGE_MIGRATION_SCOPE");
var catalog=Environment.GetEnvironmentVariable("KAFE2_STAGE_EXPECTED_CATALOG");
var user=Environment.GetEnvironmentVariable("KAFE2_STAGE_EXPECTED_MIGRATION_USER");
var raw=Environment.GetEnvironmentVariable("KAFE2_STAGE_MIGRATION_SQL");
if(!TryConnection(approved,catalog,user,raw,out var settings))
{Console.Error.WriteLine("STOP: verified isolated staging identity and secure migration configuration missing; no SQL connection attempted.");return 4;}
if(action=="--apply-reviewed"&&
    (Environment.GetEnvironmentVariable("KAFE2_STAGE_MIGRATION_AUTHORIZATION")!="apply-reviewed-e49c867-to-verified-new-stage-only"||
     Environment.GetEnvironmentVariable("KAFE2_STAGE_BACKUP_CONFIRMED")!="verified-stage-backup-before-migration"))
{Console.Error.WriteLine("STOP: explicit staged migration and backup confirmation missing; no SQL connection attempted.");return 5;}
int completed=0;string current="preflight";
try
{
    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));var ct=timeout.Token;
    await using var sql=new SqlConnection(settings!.ConnectionString);
    await sql.OpenAsync(ct);
    await RequireIdentity(sql,catalog!,user!,ct);
    await using(var check=sql.CreateCommand())
    {
        check.CommandTimeout=8;
        // Metadata only. Require a genuinely new catalog with structural rights visible as owner.
        check.CommandText="SELECT IS_MEMBER('db_owner'), HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL'), HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE'), HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE VIEW'), HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','ALTER ANY SCHEMA'), (SELECT COUNT_BIG(*) FROM sys.objects WHERE is_ms_shipped=0 AND type IN ('U','V','P','PC','FN','IF','TF','TR','SN','SO','ET'));";
        await using var row=await check.ExecuteReaderAsync(ct);
        if(!await row.ReadAsync(ct)||row.IsDBNull(0)||row.IsDBNull(1)||(row.GetInt32(0)!=1&&row.GetInt32(1)!=1)||
            Enumerable.Range(2,3).Any(i=>row.IsDBNull(i)||row.GetInt32(i)!=1)||row.IsDBNull(5)||row.GetInt64(5)!=0)
            throw new InvalidOperationException("Target is not an empty new stage with verified DDL authority.");
    }
    Console.WriteLine("PASS exact TLS stage identity, empty catalog metadata and required DDL authority. No writes in preflight.");
    if(action=="--preflight")return 0;
    // These are session settings, not database-level settings. Do not recover/retry failed batches.
    await using(var session=sql.CreateCommand())
    {
        session.CommandTimeout=5;session.CommandText="SET XACT_ABORT ON; SET NOCOUNT ON; SET LOCK_TIMEOUT 15000;";await session.ExecuteNonQueryAsync(ct);
    }
    var done=new Dictionary<string,List<string>>(StringComparer.Ordinal);
    foreach(var batch in batches)
    {
        current=batch.File+"/"+batch.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await RequireIdentity(sql,catalog!,user!,ct);
        await RequireNoOpenTransaction(sql,ct);
        // Stage-only approved SQL from the pinned corrected pack, not a string from a user or provider.
        await using(var cmd=sql.CreateCommand())
        {
            cmd.CommandTimeout=60;cmd.CommandText=batch.Sql;await cmd.ExecuteNonQueryAsync(ct);
        }
        await RequireNoOpenTransaction(sql,ct);
        if(!done.TryGetValue(batch.History,out var expected))done[batch.History]=expected=[];
        if(batch.MigrationId is { } id)expected.Add(id);
        await RequireHistory(sql,batch.History,expected,ct);
        completed++;
        Console.WriteLine($"PASS actual staged batch {current}; verified committed history count={expected.Count}.");
    }
    if(completed!=73||done.Values.Sum(x=>x.Count)!=70)throw new InvalidOperationException("Incomplete migration result.");
    foreach(var pair in done)await RequireHistory(sql,pair.Key,pair.Value,ct);
    Console.WriteLine("PASS 70 migrations and 73 batches verified. No stage marker, test data or portal activation performed.");return 0;
}
catch(SqlException ex)
{Console.Error.WriteLine($"STOP: SQL error {ex.Number} at {current}; {completed} prior batches verified. No retry. Prior commits may remain; review stage and backup before any further work.");return 6;}
catch(OperationCanceledException)
{Console.Error.WriteLine($"STOP: deadline at {current}; {completed} verified prior batches, no retry. Inspect stage before continuing.");return 7;}
catch(Exception ex) when(ex is InvalidOperationException or InvalidCastException)
{Console.Error.WriteLine($"STOP: target/permission/history/transaction evidence failed at {current}; {completed} prior batches verified. No retry.");return 8;}

static async Task RequireIdentity(SqlConnection sql,string catalog,string user,CancellationToken ct)
{
    await using var cmd=sql.CreateCommand();cmd.CommandTimeout=5;cmd.CommandText="SELECT DB_NAME(), ORIGINAL_LOGIN();";await using var reader=await cmd.ExecuteReaderAsync(ct);
    if(!await reader.ReadAsync(ct)||reader.IsDBNull(0)||reader.IsDBNull(1)||!string.Equals(reader.GetString(0),catalog,StringComparison.OrdinalIgnoreCase)||!string.Equals(reader.GetString(1),user,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Wrong stage identity.");
}
static async Task RequireNoOpenTransaction(SqlConnection sql,CancellationToken ct)
{
    await using var cmd=sql.CreateCommand();cmd.CommandTimeout=5;cmd.CommandText="SELECT @@TRANCOUNT, CONVERT(int,XACT_STATE());";await using var reader=await cmd.ExecuteReaderAsync(ct);
    if(!await reader.ReadAsync(ct)||reader.IsDBNull(0)||reader.IsDBNull(1)||reader.GetInt32(0)!=0||reader.GetInt32(1)!=0)throw new InvalidOperationException("Unexpected transaction state.");
}
static async Task RequireHistory(SqlConnection sql,string history,IReadOnlyCollection<string> expected,CancellationToken ct)
{
    var name=history switch{"__EFMigrationsHistory"=>"dbo.__EFMigrationsHistory","__GrowthMigrationsHistory"=>"v2.__GrowthMigrationsHistory","__KafeV3WebMigrationsHistory"=>"dbo.__KafeV3WebMigrationsHistory",_=>throw new InvalidOperationException("Unknown history table.")};
    await using var cmd=sql.CreateCommand();cmd.CommandTimeout=5;cmd.CommandText="SELECT MigrationId FROM "+name+";";
    await using var reader=await cmd.ExecuteReaderAsync(ct);var actual=new List<string>();while(await reader.ReadAsync(ct)){if(reader.IsDBNull(0)||actual.Count>=256)throw new InvalidOperationException("Invalid history rows.");actual.Add(reader.GetString(0));}
    if(!actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))throw new InvalidOperationException("Unexpected committed history.");
}
static bool TryConnection(string? scope,string? catalog,string? user,string? raw,out SqlConnectionStringBuilder? result)
{
    result=null;
    if(scope!="kafe2-test.runasp.net:verified-new-stage-migration"||catalog is null||!Regex.IsMatch(catalog,@"\Adb[0-9]{3,12}\z",RegexOptions.CultureInvariant)||catalog=="db88244"||user!=catalog||string.IsNullOrWhiteSpace(raw)||raw.Length>4096)return false;
    try{
        var cs=new SqlConnectionStringBuilder(raw);var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Data Source","Initial Catalog","User ID","Password","Encrypt","Trust Server Certificate","Persist Security Info","Integrated Security","Connect Timeout","Pooling","Multiple Active Result Sets"};
        if(!cs.Keys.Cast<string>().Where(cs.ShouldSerialize).All(keys.Contains)||!string.Equals(cs.DataSource,catalog+".public.databaseasp.net",StringComparison.OrdinalIgnoreCase)||!string.Equals(cs.InitialCatalog,catalog,StringComparison.OrdinalIgnoreCase)||!string.Equals(cs.UserID,user,StringComparison.Ordinal)||cs.Password.Length is <12 or >128||cs.TrustServerCertificate||cs.PersistSecurityInfo||cs.IntegratedSecurity||!cs.ShouldSerialize("Encrypt")||(!cs.Encrypt.Equals(SqlConnectionEncryptOption.Mandatory)&&!cs.Encrypt.Equals(SqlConnectionEncryptOption.Strict)))return false;
        cs.Pooling=false;cs.ConnectRetryCount=0;cs.ConnectTimeout=8;cs.MultipleActiveResultSets=false;result=cs;return true;
    }catch(ArgumentException){return false;}catch(FormatException){return false;}
}
static int SelfTest()
{
    const string scope="kafe2-test.runasp.net:verified-new-stage-migration",catalog="db12345",user="db12345";
    const string sample="Server=db12345.public.databaseasp.net;Database=db12345;User ID=db12345;Password=SyntheticOnlyValue123;Encrypt=Mandatory;TrustServerCertificate=False";
    var n=0;void Check(bool ok){if(!ok)throw new InvalidOperationException("Guard case "+(n+1));n++;}
    bool V(string s,string? a=scope,string? c=catalog,string? u=user)=>TryConnection(a,c,u,s,out _);
    Check(V(sample));Check(V(sample.Replace("Mandatory","Strict")));Check(!V(sample,a:null));Check(!V(sample,a:"kafe2.runasp.net:verified-new-stage-migration"));
    Check(!V(sample,c:"db88244"));Check(!V(sample,c:"master"));Check(!V(sample,u:"db12345_runtime"));
    Check(!V(sample.Replace(".public.databaseasp.net",".databaseasp.net")));Check(!V(sample.Replace(".public.databaseasp.net",".public.databaseasp.net.evil.example")));
    Check(!V(sample.Replace("Database=db12345","Database=db54321")));Check(!V(sample.Replace("Mandatory","Optional")));Check(!V(sample.Replace("Encrypt=Mandatory;","")));
    Check(!V(sample.Replace("Certificate=False","Certificate=True")));Check(!V(sample+";Integrated Security=true"));Check(!V(sample+";Failover Partner=x.example"));Check(!V(sample+";AttachDbFilename=temp.mdf"));Check(!V(sample+";Persist Security Info=true"));
    Check(TryConnection(scope,catalog,user,sample,out var cs)&&!cs!.Pooling&&cs.ConnectRetryCount==0&&!cs.MultipleActiveResultSets);
    Console.WriteLine($"PASS {n}/{n} offline migration connection gates. No SQL opened.");return 0;
}
static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
static byte[] ReadFile(string root,string name){var path=Path.Combine(root,name);if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Missing or linked artifact.");return File.ReadAllBytes(path);}
static IReadOnlyList<Batch> ReadPlan(string dir)
{
    var root=Path.GetFullPath(dir);if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Invalid artifact root.");
    var planBytes=ReadFile(root,"batch-review-plan.json");var manifestBytes=ReadFile(root,"review-manifest.json");
    if(Hash(manifestBytes)!="0BB560CC250182815C6692EC0AF0FF3FBE41F9ECF00C8F807DB81796036213B7"||Hash(planBytes)!="21A5D17996E5CEA4E66B7B71B00E95E0DD9C29644E0AEE01EAA894C2C1057C0A")throw new InvalidOperationException("Unreviewed manifest or plan.");
    using var manifest=JsonDocument.Parse(manifestBytes);using var plan=JsonDocument.Parse(planBytes);
    if(!string.Equals(plan.RootElement.GetProperty("sourceManifestSha256").GetString(),Hash(manifestBytes),StringComparison.OrdinalIgnoreCase)||manifest.RootElement.GetProperty("stagePackageSourceSha").GetString()!="e49c86712279a2f797e5851998ea2547cc742455"||manifest.RootElement.GetProperty("stagePackageSha256").GetString()!="6120b2b283d27271ba26516da39eee8ff120cb464468c20450c394a9f7a1de31")throw new InvalidOperationException("Stage package mismatch.");
    var schemas=manifest.RootElement.GetProperty("schemaOrder").EnumerateArray().ToArray();var rows=plan.RootElement.GetProperty("batches").EnumerateArray().ToArray();
    string[] names=["01-V1.sql","02-V2.sql","03-V3.sql"];if(schemas.Length!=3||rows.Length!=73)throw new InvalidOperationException("Unexpected plan size.");
    var list=new List<Batch>();int next=0;
    for(var i=0;i<names.Length;i++){
        var schema=schemas[i];var file=names[i];var bytes=ReadFile(root,file);var digest=Hash(bytes);var text=Encoding.UTF8.GetString(bytes);var history=schema.GetProperty("history").GetString()!;var migrations=schema.GetProperty("migrations").EnumerateArray().Select(x=>x.GetString()!).ToArray();
        if(schema.GetProperty("file").GetString()!=file||!string.Equals(digest,schema.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Script hash mismatch.");
        int prev=0;for(int j=0;j<=migrations.Length;j++){
            if(next>=rows.Length)throw new InvalidOperationException("Unexpected plan end.");var row=rows[next++];var expected=j==0?null:migrations[j-1];var start=row.GetProperty("startOffset").GetInt32();var length=row.GetProperty("length").GetInt32();
            if(row.GetProperty("file").GetString()!=file||row.GetProperty("history").GetString()!=history||row.GetProperty("migrationId").GetString()!=expected||row.GetProperty("batch").GetInt32()!=j+1||row.GetProperty("historySetup").GetBoolean()!=(j==0)||start<prev||length<=0||start>text.Length-length||!string.Equals(row.GetProperty("fileSha256").GetString(),digest,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Invalid batch.");
            var fragment=text.Substring(start,length);prev=start+length;if(!string.Equals(Hash(Encoding.UTF8.GetBytes(fragment)),row.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Batch hash mismatch.");list.Add(new(file,history,expected,j+1,fragment));
        }
    }
    if(list.Count!=73||list.Count(x=>x.MigrationId is not null)!=70||list.Where(x=>x.MigrationId is not null).Select(x=>x.MigrationId).Distinct(StringComparer.Ordinal).Count()!=70)throw new InvalidOperationException("Incomplete plan.");return list;
}
record Batch(string File,string History,string? MigrationId,int Number,string Sql);
