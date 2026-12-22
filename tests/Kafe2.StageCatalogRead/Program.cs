using Microsoft.Data.SqlClient;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Read-only SQL schema receipt; no data queries or migrations. Only after independent
// control-panel verification of the separate stage and temporary read-only account.
if(args is ["--self-test"]){SelfTest();ReceiptSelfTest();return 0;}
if(args is ["--validate-query",var queryOnly]){if(!TryQuery(queryOnly,out _)){Console.Error.WriteLine("STOP wrong pinned query; no connection.");return 3;}Console.WriteLine("PASS pinned query digest; no connection.");return 0;}
if(args is not ["--export-schema",var inputQuery,var outFile]||!ValidOutput(outFile)||!TryQuery(inputQuery,out var query)){
    Console.Error.WriteLine("STOP expected pinned metadata query and a fresh stage-schema-<hex>.json; no connection.");return 3;}
var staged=Environment.GetEnvironmentVariable("KAFE2_STAGE_APPROVAL");
var catalog=Environment.GetEnvironmentVariable("KAFE2_STAGE_EXPECTED_CATALOG");
var principal=Environment.GetEnvironmentVariable("KAFE2_STAGE_EXPECTED_READONLY_USER");
var input=Environment.GetEnvironmentVariable("KAFE2_STAGE_READONLY_SQL");
var auth=Environment.GetEnvironmentVariable("KAFE2_STAGE_SCHEMA_AUTHORIZATION");
if(auth!="verified-isolated-schema-readonly-v1"||!TryReadOnlyConnection(staged,catalog,principal,input,out var settings)){
 Console.Error.WriteLine("STOP missing independently verified isolated staging scope or TLS/readonly identity; no connection.");return 4;}
settings!.Pooling=false;settings.ConnectTimeout=8;settings.ConnectRetryCount=0;settings.MultipleActiveResultSets=false;
try{
 using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
 await using var connection=new SqlConnection(settings.ConnectionString);await connection.OpenAsync(deadline.Token);
 // Recheck target and permission prerequisites in the SAME connection used for metadata.
 await using(var cmd=connection.CreateCommand()){
 cmd.CommandTimeout=5;cmd.CommandText="""
 SELECT DB_NAME(), ORIGINAL_LOGIN(),
 IS_MEMBER('db_owner'), IS_MEMBER('db_datawriter'), IS_MEMBER('db_ddladmin'),
 IS_MEMBER('db_securityadmin'), IS_MEMBER('db_accessadmin'),
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL'),
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE'),
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','ALTER ANY SCHEMA'),
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','INSERT'),
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','UPDATE'),
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','DELETE'),
 HAS_PERMS_BY_NAME('dbo','SCHEMA','INSERT'), HAS_PERMS_BY_NAME('dbo','SCHEMA','UPDATE'),
 HAS_PERMS_BY_NAME('dbo','SCHEMA','DELETE'), HAS_PERMS_BY_NAME('dbo','SCHEMA','ALTER');
 """;
 await using var row=await cmd.ExecuteReaderAsync(deadline.Token);
 if(!await row.ReadAsync(deadline.Token)||row.IsDBNull(0)||row.IsDBNull(1)||row.GetString(0)!=catalog||row.GetString(1)!=principal)throw new InvalidOperationException("Target identity mismatch.");
 for(int i=2;i<row.FieldCount;i++)if(row.IsDBNull(i)||row.GetInt32(i)!=0)throw new InvalidOperationException("Unexpected or unverified write/DDL permission.");
 if(await row.ReadAsync(deadline.Token)||await row.NextResultAsync(deadline.Token))throw new InvalidOperationException("Unexpected extra preflight result.");
 }
 var chunks=new StringBuilder();int chunkCount=0;
 await using(var cmd=connection.CreateCommand()){
 cmd.CommandTimeout=15;cmd.CommandText=query!;
 await using var reader=await cmd.ExecuteReaderAsync(deadline.Token);
 if(reader.FieldCount!=1)throw new InvalidOperationException("Metadata shape invalid.");
 while(await reader.ReadAsync(deadline.Token)){
   if(reader.IsDBNull(0))throw new InvalidOperationException("Null JSON chunk.");
   Append(chunks,reader.GetString(0));chunkCount++;
 }
 if(chunkCount==0||await reader.NextResultAsync(deadline.Token))throw new InvalidOperationException("No single metadata JSON result.");
 }
 var bytes=Receipt(chunks.ToString(),catalog!);
 // Fresh atomic receipt with no password, application rows or data-bearing logs.
 var temp=outFile+"."+Guid.NewGuid().ToString("N")+".tmp";
 try{using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))f.Write(bytes);File.Move(temp,outFile,false);}finally{if(File.Exists(temp))File.Delete(temp);}
 Console.WriteLine($"PASS verified read-only staging identity, exact pinned metadata SELECT, {chunkCount} JSON chunk(s), {bytes.Length} bytes. SHA256={Convert.ToHexString(SHA256.HashData(bytes))}.");
 Console.WriteLine("Catalog comparison is separate; this is not data-level SQL integration, deployment or stage acceptance.");return 0;
}catch(SqlException){Console.Error.WriteLine("STOP SQL connection/query rejected; no retry or raw SQL error disclosure.");return 5;}
catch(OperationCanceledException){Console.Error.WriteLine("STOP deadline; no retry.");return 6;}
catch(InvalidOperationException){Console.Error.WriteLine("STOP identity, privilege or metadata receipt mismatch.");return 7;}
catch(JsonException){Console.Error.WriteLine("STOP metadata JSON invalid.");return 7;}
catch(IOException){Console.Error.WriteLine("STOP could not safely create receipt file.");return 8;}
catch(UnauthorizedAccessException){Console.Error.WriteLine("STOP could not safely create receipt file.");return 8;}

static bool ValidOutput(string name)=>Regex.IsMatch(name,@"\Astage-schema-[a-f0-9]{8,16}\.json\z",RegexOptions.CultureInvariant)&&!File.Exists(name)&&!Directory.Exists(name);
static bool TryQuery(string p,out string? q){q=null;try{if(Path.GetFileName(p)!="StageSchemaMetadata.sql"||!File.Exists(p)||(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0||new FileInfo(p).Length>32768)return false;var data=File.ReadAllBytes(p);if(!string.Equals(Convert.ToHexString(SHA256.HashData(data)),"2187958a840b11075976fd35a8ff29aa6ae869f0503a593211c9b3fae63370a2",StringComparison.OrdinalIgnoreCase))return false;q=new UTF8Encoding(false,true).GetString(data);return true;}catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}catch(ArgumentException){return false;}}
static void Append(StringBuilder s,string chunk){if(chunk.Length>8*1024*1024-s.Length)throw new InvalidOperationException("Schema snapshot bound.");s.Append(chunk);}
static byte[] Receipt(string json,string catalog){
 var bytes=new UTF8Encoding(false,true).GetBytes(json);if(bytes.Length>16*1024*1024)throw new InvalidOperationException("Schema snapshot bound.");using var doc=JsonDocument.Parse(bytes);var r=doc.RootElement;
 if(r.ValueKind!=JsonValueKind.Object||r.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).ToArray() is not ["catalog","tables","triggers","views"]||r.GetProperty("catalog").ValueKind!=JsonValueKind.String||r.GetProperty("catalog").GetString()!=catalog||new[]{"tables","views","triggers"}.Any(x=>r.GetProperty(x).ValueKind!=JsonValueKind.Array))throw new InvalidOperationException("Metadata receipt shape or target invalid.");
 return bytes;
}
static void ReceiptSelfTest(){int count=0;void Check(bool v){if(!v)throw new Exception("Receipt self test failed "+count);count++;}void Reject(Action a){try{a();}catch(InvalidOperationException){count++;return;}catch(JsonException){count++;return;}throw new Exception("Unexpected receipt acceptance");}
 const string good="{\"catalog\":\"db12345\",\"tables\":[],\"views\":[],\"triggers\":[]}";var b=new StringBuilder();Append(b,good[..20]);Append(b,good[20..]);Check(Encoding.UTF8.GetString(Receipt(b.ToString(),"db12345"))==good);
 Reject(()=>Receipt(good,"db12346"));Reject(()=>Receipt(good.Replace("[]","null"),"db12345"));Reject(()=>Receipt(good.Replace("\"catalog\":","\"wrong\":"),"db12345"));Reject(()=>Receipt(good[..^1],"db12345"));Reject(()=>Receipt(good.Replace("\"tables\":", "\"catalog\":\"db12345\",\"tables\":"),"db12345"));Reject(()=>Receipt(good.Insert(1,"\"secret\":\"synthetic\","),"db12345"));Reject(()=>Append(new StringBuilder(),new string('x',8*1024*1024+1)));Check(!ValidOutput("../stage-schema-12345678.json"));Check(!ValidOutput("not-receipt.json"));Check(!TryQuery("bogus.sql",out _));
 Console.WriteLine($"PASS {count}/{count} metadata receipt/filename/query/chunk controls; no connection.");}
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
