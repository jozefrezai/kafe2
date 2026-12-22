using Microsoft.Data.SqlClient;
using System.Text.RegularExpressions;

// A read-only probe, not a deployment command or database migration. The operator must
// first verify the separate staging site/database in the provider control panel.
if (args is ["--self-test"]) return SelfTest();
if (args is not ["--verify-readonly"])
{
    Console.Error.WriteLine("Use --self-test (offline) or --verify-readonly after verified staging setup.");
    return 2;
}
var staged = Environment.GetEnvironmentVariable("KAFE2_STAGE_APPROVAL");
var catalog = Environment.GetEnvironmentVariable("KAFE2_STAGE_EXPECTED_CATALOG");
var principal = Environment.GetEnvironmentVariable("KAFE2_STAGE_EXPECTED_READONLY_USER");
var input = Environment.GetEnvironmentVariable("KAFE2_STAGE_READONLY_SQL");
if (!TryReadOnlyConnection(staged,catalog,principal,input,out var settings))
{
    Console.Error.WriteLine("STOP: staging target, restricted user or TLS prerequisites are not verified; no connection made.");
    return 3;
}
// Disable pooling and retries; a wrong login must not start a lockout loop.
settings!.Pooling=false;settings.ConnectTimeout=8;settings.ConnectRetryCount=0;
try
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    await using var connection = new SqlConnection(settings.ConnectionString);
    await connection.OpenAsync(deadline.Token);
    await using var command = connection.CreateCommand();
    command.CommandTimeout=5;
    // Metadata only; do not read user rows, credentials, or application records.
    command.CommandText="""
      SELECT DB_NAME(), ORIGINAL_LOGIN(),
        IS_MEMBER('db_owner'), IS_MEMBER('db_datawriter'), IS_MEMBER('db_ddladmin'),
        IS_MEMBER('db_securityadmin'), IS_MEMBER('db_accessadmin'),
        HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL'),
        HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE'),
        HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','ALTER ANY SCHEMA'),
        HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','INSERT'),
        HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','UPDATE'),
        HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','DELETE'),
        HAS_PERMS_BY_NAME('dbo','SCHEMA','INSERT'),
        HAS_PERMS_BY_NAME('dbo','SCHEMA','UPDATE'),
        HAS_PERMS_BY_NAME('dbo','SCHEMA','DELETE'),
        HAS_PERMS_BY_NAME('dbo','SCHEMA','ALTER');
      """;
    await using var row = await command.ExecuteReaderAsync(deadline.Token);
    if (!await row.ReadAsync(deadline.Token) || row.IsDBNull(0) || row.IsDBNull(1) ||
        !string.Equals(row.GetString(0),catalog,StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(row.GetString(1),principal,StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Target identity mismatch.");
    for (var i=2;i<row.FieldCount;i++)
        if (row.IsDBNull(i)||row.GetInt32(i)!=0) throw new InvalidOperationException("Unexpected or unverified write/DDL permission.");
    Console.WriteLine("PASS: encrypted single read-only connection and exact staging identity; sampled DML/DDL privileges absent.");
    Console.WriteLine("This is not proof of an empty/synthetic schema, all object-level permissions, migration readiness or SQL integration tests.");
    return 0;
}
catch (SqlException) { Console.Error.WriteLine("STOP: SQL connection/preflight rejected. Verify provider configuration; do not retry blindly.");return 4; }
catch (OperationCanceledException) { Console.Error.WriteLine("STOP: staging SQL preflight deadline expired; no automatic retry.");return 5; }
catch (InvalidOperationException) { Console.Error.WriteLine("STOP: staging identity or restricted permission verification failed.");return 6; }

static bool TryReadOnlyConnection(string? approval,string? catalog,string? principal,string? input,out SqlConnectionStringBuilder? result)
{
    result=null;
    if(approval!="kafe2-test.runasp.net:verified-readonly" || catalog is null ||
        !Regex.IsMatch(catalog,@"\Adb[0-9]{3,12}\z",RegexOptions.CultureInvariant) ||
        // Previous unwired guard used this unverified catalog for the public site. Never target it here.
        catalog=="db88244" || principal is null ||
        !Regex.IsMatch(principal,@"\A"+Regex.Escape(catalog)+@"[A-Za-z0-9_-]{1,48}\z",RegexOptions.CultureInvariant) ||
        string.IsNullOrWhiteSpace(input)||input.Length>4096) return false;
    try
    {
        var cs=new SqlConnectionStringBuilder(input);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Data Source","Initial Catalog","User ID","Password","Encrypt",
            "Trust Server Certificate","Persist Security Info","Integrated Security","Connect Timeout","Pooling","Multiple Active Result Sets"};
        if(!cs.Keys.Cast<string>().Where(cs.ShouldSerialize).All(allowed.Contains) ||
            !string.Equals(cs.DataSource,catalog+".public.databaseasp.net",StringComparison.OrdinalIgnoreCase)||
            !string.Equals(cs.InitialCatalog,catalog,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(cs.UserID,principal,StringComparison.Ordinal)||cs.Password.Length<12||cs.Password.Length>128||
            cs.IntegratedSecurity||cs.TrustServerCertificate||cs.PersistSecurityInfo||!cs.ShouldSerialize("Encrypt")||
            (!cs.Encrypt.Equals(SqlConnectionEncryptOption.Mandatory)&&!cs.Encrypt.Equals(SqlConnectionEncryptOption.Strict)))return false;
        result=cs;return true;
    }
    catch(ArgumentException){return false;}
    catch(FormatException){return false;}
}

static int SelfTest()
{
    const string mode="kafe2-test.runasp.net:verified-readonly",catalog="db12345",user="db12345_readonly";
    const string valid="Server=db12345.public.databaseasp.net;Database=db12345;User ID=db12345_readonly;Password=OnlySyntheticValue123;Encrypt=Mandatory;TrustServerCertificate=False;MultipleActiveResultSets=True";
    int count=0;
    void Check(bool v){if(!v)throw new InvalidOperationException("Offline guard case "+(count+1));count++;}
    bool V(string s,string? m=mode,string? c=catalog,string? u=user)=>TryReadOnlyConnection(m,c,u,s,out _);
    Check(V(valid));Check(V(valid.Replace("Mandatory","Strict")));
    Check(!V(valid,m:null));Check(!V(valid,m:"kafe2.runasp.net:verified-readonly"));
    Check(!V(valid,c:"db88244"));Check(!V(valid,c:"master"));Check(!V(valid,u:catalog));
    Check(!V(valid.Replace(".public.databaseasp.net",".databaseasp.net")));
    Check(!V(valid.Replace(".public.databaseasp.net",".public.databaseasp.net.example.test")));
    Check(!V(valid.Replace("db12345.public.databaseasp.net","127.0.0.1")));
    Check(!V(valid.Replace("Database=db12345","Database=db54321")));
    Check(!V(valid.Replace("User ID=db12345_readonly","User ID=db12345")));
    Check(!V(valid.Replace("Mandatory","Optional")));Check(!V(valid.Replace("Encrypt=Mandatory;","")));
    Check(!V(valid.Replace("Certificate=False","Certificate=True")));
    Check(!V(valid+";Integrated Security=true"));Check(!V(valid+";Persist Security Info=true"));
    Check(!V(valid+";Failover Partner=other.example"));Check(!V(valid+";AttachDbFilename=synthetic.mdf"));
    Check(!V(valid+";HostNameInCertificate=other.example"));Check(!V(valid+";Server Certificate=synthetic.cer"));
    Check(!V(valid.Replace("OnlySyntheticValue123","short")));Check(!V("bad connection"));
    Console.WriteLine($"PASS {count}/{count} offline staging SQL connection guard cases. No SQL opened.");return 0;
}
