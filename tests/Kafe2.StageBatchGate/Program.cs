using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Offline-only rehearsal. It has NO network or SQL client. Actual staged migration execution
// must be separately authorized with independently verified stage identity and backup.
if(args is not ["--offline-rehearse",var directory]||!Regex.IsMatch(directory,@"\Aartifacts/stage-migrations-fixed-[a-f0-9]{8,16}\z",RegexOptions.CultureInvariant))return 2;
if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>x.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)||x.StartsWith("ConnectionStrings__",StringComparison.OrdinalIgnoreCase)))return 3;
var root=Path.GetFullPath(directory);
if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)return 4;
var planBytes=ReadFile(root,"batch-review-plan.json");var manifestBytes=ReadFile(root,"review-manifest.json");
if(Hash(manifestBytes)!="0BB560CC250182815C6692EC0AF0FF3FBE41F9ECF00C8F807DB81796036213B7"||Hash(planBytes)!="21A5D17996E5CEA4E66B7B71B00E95E0DD9C29644E0AEE01EAA894C2C1057C0A")return 4;
using var manifest=JsonDocument.Parse(manifestBytes);using var plan=JsonDocument.Parse(planBytes);
if(!string.Equals(plan.RootElement.GetProperty("sourceManifestSha256").GetString(),Hash(manifestBytes),StringComparison.OrdinalIgnoreCase)||
    manifest.RootElement.GetProperty("stagePackageSourceSha").GetString()!="e49c86712279a2f797e5851998ea2547cc742455"||
    manifest.RootElement.GetProperty("stagePackageSha256").GetString()!="6120b2b283d27271ba26516da39eee8ff120cb464468c20450c394a9f7a1de31")return 4;
var schemas=manifest.RootElement.GetProperty("schemaOrder").EnumerateArray().ToArray();var rows=plan.RootElement.GetProperty("batches").EnumerateArray().ToArray();
string[] names=["01-V1.sql","02-V2.sql","03-V3.sql"];
string[] hashes=["fe62ebd0aa8aa6ac1d1d1fcb6fe5da32d8c455c8704561bdc4b947aba80fa3e3","b771c90d91d1f49ea099b65f9a7ea63ee998d63daabcdcc42fe946b739fd839e","0d32a0465ebd610dd22798ed70bd08cf9895dad9a68dccd7313c7e4c69e01df3"];
if(schemas.Length!=3||rows.Length!=73)return 4;
var list=new List<Batch>();int next=0;
for(var i=0;i<names.Length;i++)
{
    var schema=schemas[i];var file=names[i];var bytes=ReadFile(root,file);var digest=Hash(bytes);var raw=Encoding.UTF8.GetString(bytes);
    var history=schema.GetProperty("history").GetString()!;var migrations=schema.GetProperty("migrations").EnumerateArray().Select(x=>x.GetString()!).ToArray();
    if(schema.GetProperty("file").GetString()!=file||!string.Equals(digest,hashes[i],StringComparison.OrdinalIgnoreCase)||!string.Equals(digest,schema.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))return 4;
    int prevEnd=0;
    for(int j=0;j<=migrations.Length;j++){
        if(next>=rows.Length)return 4;var row=rows[next++];var expected=j==0?null:migrations[j-1];var start=row.GetProperty("startOffset").GetInt32();var length=row.GetProperty("length").GetInt32();
        if(row.GetProperty("file").GetString()!=file||row.GetProperty("history").GetString()!=history||row.GetProperty("migrationId").GetString()!=expected||row.GetProperty("batch").GetInt32()!=j+1||row.GetProperty("historySetup").GetBoolean()!=(j==0)||start<prevEnd||length<=0||start>raw.Length-length||!string.Equals(row.GetProperty("fileSha256").GetString(),digest,StringComparison.OrdinalIgnoreCase))return 4;
        var fragment=raw.Substring(start,length);prevEnd=start+length;if(!string.Equals(Hash(Encoding.UTF8.GetBytes(fragment)),row.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))return 4;
        list.Add(new Batch(file,history,expected,j+1));
    }
}
if(next!=73||list.Count(x=>x.MigrationId is not null)!=70||list.Where(x=>x.MigrationId is not null).Select(x=>x.MigrationId).Distinct(StringComparer.Ordinal).Count()!=70)return 4;
Console.WriteLine("PASS 73 exact plan entries linked to verified stage package and 70 unique migration identifiers.");
void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);Console.WriteLine("PASS "+label);}
// All calls below are in-memory fakes: no SQL text passed to executor, no connections can open.
var success=new FakeExecutor();Check(await Rehearse(list,success)&&success.Calls==73,"all batches in strict order in successful rehearsal");
foreach(var pos in new[]{1,2,39,40,59,60,73}){
    var faulty=new FakeExecutor(failOn:pos);Check(!await Rehearse(list,faulty)&&faulty.Calls==pos,"stop on first failed batch "+pos);
}
foreach(var pos in new[]{1,2,40,73}){
    var wrong=new FakeExecutor(wrongHistoryOn:pos);Check(!await Rehearse(list,wrong)&&wrong.Calls==pos,"stop on missing/unexpected history at batch "+pos);
}
var changed=new FakeExecutor(wrongTargetOn:4);Check(!await Rehearse(list,changed)&&changed.Calls==3,"target change stops before next batch");
Console.WriteLine("PASS 13/13 fail-fast rehearsals against exact offline manifest. SQL not executed.");return 0;

static byte[] ReadFile(string root,string name){var path=Path.Combine(root,name);if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Missing or linked artifact.");return File.ReadAllBytes(path);}
static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
static async Task<bool> Rehearse(IReadOnlyList<Batch> plan,FakeExecutor executor)
{
    var completed=new Dictionary<string,int>(StringComparer.Ordinal);
    foreach(var entry in plan){
        if(!await executor.VerifyTarget())return false;
        var expected=completed.GetValueOrDefault(entry.History)+(entry.MigrationId is null?0:1);
        var result=await executor.ExecuteFake(entry,expected);
        if(!result.Success||!result.HistoryTableExists||result.HistoryCount!=expected||result.MigrationId!=entry.MigrationId)return false;
        completed[entry.History]=expected;
    }
    return completed.Values.Sum()==70&&completed.Count==3;
}
record Batch(string File,string History,string? MigrationId,int Number);
record Outcome(bool Success,bool HistoryTableExists,int HistoryCount,string? MigrationId);
sealed class FakeExecutor(int failOn=0,int wrongHistoryOn=0,int wrongTargetOn=0)
{
    public int Calls{get;private set;}
    public Task<bool> VerifyTarget()=>Task.FromResult(Calls+1!=wrongTargetOn);
    public Task<Outcome> ExecuteFake(Batch entry,int expected)
    {
        Calls++;
        return Task.FromResult(Calls==failOn?new Outcome(false,false,0,null):Calls==wrongHistoryOn?new Outcome(true,false,expected+1,"wrong"):new Outcome(true,true,expected,entry.MigrationId));
    }
}
