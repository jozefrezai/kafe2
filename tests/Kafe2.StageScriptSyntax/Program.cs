using Microsoft.SqlServer.TransactSql.ScriptDom;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// Parse offline only; not a SQL executor or database connection tool. The input is
// generated from the exact staged Infrastructure assembly and checked by its manifest.
if(args is ["--self-test"])
{
    Check(Scan("CREATE TABLE dbo.SyntheticFixture(Id int);").Safe,"valid statement");
    Check(!Scan("CREATE TABLE dbo.SyntheticFixture(;").Safe,"syntax error rejected");
    Check(!Scan("DROP DATABASE [SyntheticOnly];").Safe,"database drop rejected");
    Check(!Scan("ALTER DATABASE [SyntheticOnly] SET SINGLE_USER;").Safe,"database alter rejected");
    Check(!Scan("EXEC(N'CREATE DATABASE [SyntheticOnly];');").Safe,"nested database create rejected");
    Check(!Scan("TRUNCATE TABLE dbo.SyntheticFixture;").Safe,"truncate rejected");
    Check(!Scan("DELETE FROM dbo.SyntheticFixture;").Safe,"delete rejected");
    Check(!Scan("USE [master];").Safe,"catalog switch rejected");
    Check(!Scan("EXEC(N'DROP TABLE dbo.SyntheticFixture;');").Safe,"nested destructive dynamic statement rejected");
    Check(Scan("EXEC(N'CREATE UNIQUE INDEX IX_Synthetic ON dbo.SyntheticFixture(Id);');").Safe,"literal dynamic syntax parsed");
    Check(!Scan("DECLARE @q nvarchar(max)=N'SELECT 1'; EXEC(@q);").Safe,"unresolved dynamic SQL rejected");
    Check(!Scan("ALTER TABLE dbo.SyntheticFixture DROP COLUMN Id;").Safe,"column drop rejected");
    const string raw="IF NOT EXISTS (\n    SELECT * FROM [__EFMigrationsHistory]\n    WHERE [MigrationId] = N'20261222000000_Test'\n)\nBEGIN\n    CREATE VIEW dbo.SyntheticView AS SELECT 1 AS Id;\nEND;\n";
    var corrected=Normalize(raw,"__EFMigrationsHistory",["20261222000000_Test"],out var modules);
    Check(modules.Count==1&&!Scan(raw).Safe&&Scan(corrected).Safe,"guarded module normalized without SQL");
    var untouched=Normalize(corrected,"__EFMigrationsHistory",["20261222000000_Test"],out var none);
    Check(none.Count==0&&untouched==corrected,"already normalized script remains byte-identical");
    Console.WriteLine("PASS 14/14 syntax review controls offline");return 0;
}
string? directory=args is ["--offline",var input]?input:args is ["--normalize",var rawInput,var output]?rawInput:args is ["--batch-plan",var planInput]?planInput:null;
var batchPlanning=args is ["--batch-plan",_];
string? destination=args is ["--normalize",_,var newOutput]?newOutput:null;
if(directory is null||!Regex.IsMatch(directory,@"\Aartifacts/stage-migrations-(?:fixed-)?[a-f0-9]{8,16}\z",RegexOptions.CultureInvariant))return 2;
if(destination is not null&&(!Regex.IsMatch(destination,@"\Aartifacts/stage-migrations-fixed-[a-f0-9]{8,16}\z",RegexOptions.CultureInvariant)||
    Directory.Exists(destination)||File.Exists(destination)||directory==destination))return 2;
if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>x.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)||x.StartsWith("ConnectionStrings__",StringComparison.OrdinalIgnoreCase)))return 3;
var root=Path.GetFullPath(directory);var manifestFile=Path.Combine(root,"review-manifest.json");
if(!File.Exists(manifestFile)||(File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||(File.GetAttributes(manifestFile)&FileAttributes.ReparsePoint)!=0)return 4;
using var manifest=JsonDocument.Parse(File.ReadAllBytes(manifestFile));
var rows=manifest.RootElement.GetProperty("schemaOrder").EnumerateArray().ToArray();
string[] names=["01-V1.sql","02-V2.sql","03-V3.sql"];
if(rows.Length!=names.Length)return 4;
var ok=true;
var correctedFiles=new List<(string Name,byte[] Bytes,object Metadata)>();
var batchPlan=new List<object>();
for(var i=0;i<names.Length;i++)
{
    var f=Path.Combine(root,names[i]);var row=rows[i];
    if(row.GetProperty("file").GetString()!=names[i]||!File.Exists(f)||(File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)return 4;
    var bytes=File.ReadAllBytes(f);var digest=Convert.ToHexString(SHA256.HashData(bytes));
    if(bytes.Length!=row.GetProperty("bytes").GetInt32()||!string.Equals(digest,row.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))return 4;
    var original=System.Text.Encoding.UTF8.GetString(bytes);
    var history=row.GetProperty("history").GetString()??throw new InvalidOperationException("Missing history table");
    var ids=row.GetProperty("migrations").EnumerateArray().Select(x=>x.GetString()??throw new InvalidOperationException("Missing migration ID")).ToArray();
    var text=original;var modules=new List<string>();
    if(destination is not null)text=Normalize(original,history,ids,out modules);
    var result=Scan(text);ok&=result.Safe;
    if(destination is not null){
        var fixedBytes=System.Text.Encoding.UTF8.GetBytes(text);
        var fixedSha=Convert.ToHexString(SHA256.HashData(fixedBytes));
        correctedFiles.Add((names[i],fixedBytes,new{file=names[i],bytes=fixedBytes.Length,sha256=fixedSha,history,migrations=ids,rawSha256=digest,wrappedModules=modules,
            syntaxReview=new{result.Batches,result.Dynamic,result.ParseErrors,blocked=result.Blocked.Count,result.UnknownDynamic,result.ReviewFlags}}));
        Console.WriteLine("  preserved "+ids.Length+" history identifiers; module wrappers="+modules.Count+", SHA256="+fixedSha);
    }
    Console.WriteLine($"{(result.Safe?"PASS":"FAIL")} {names[i]}: top-level batches={result.Batches}, parsed dynamic literals={result.Dynamic}, syntax errors={result.ParseErrors}, blocked statements={result.Blocked.Count}, unreviewed dynamic calls={result.UnknownDynamic}, constraint/index drop review flags={result.ReviewFlags}");
    if(batchPlanning&&result.Safe){
        var plan=PlanBatches(text,history,ids,names[i],digest);
        batchPlan.AddRange(plan);
        Console.WriteLine("  PASS exact batch boundaries and transaction/migration history mapping: "+plan.Count);
    }
    foreach(var error in result.Blocked)Console.WriteLine("  REVIEW: "+error);
}
if(ok&&destination is not null)
{
    var parent=Path.GetFullPath("artifacts");
    if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Artifacts parent cannot be a symbolic link.");
    var temp=Path.Combine(parent,".fixed-migrations-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
    try{
        foreach(var f in correctedFiles)File.WriteAllBytes(Path.Combine(temp,f.Name),f.Bytes);
        var review=new{status="OFFLINE REVIEW ONLY - DO NOT EXECUTE WITHOUT VERIFIED STAGING IDENTITY/BACKUP/APPROVAL",sourceManifestSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifestFile))),
            schemaOrder=correctedFiles.Select(f=>f.Metadata).ToArray()};
        File.WriteAllText(Path.Combine(temp,"review-manifest.json"),JsonSerializer.Serialize(review,new JsonSerializerOptions{WriteIndented=true}));
        Directory.Move(temp,Path.GetFullPath(destination));
    }finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
    Console.WriteLine("PASS normalized scripts and review manifest exported; no SQL executed.");
}
if(ok&&batchPlanning)
{
    var planPath=Path.Combine(root,"batch-review-plan.json");
    // Never overwrite an earlier review artifact. File contains only offsets and hashes, not executable SQL.
    using var planOutput=new FileStream(planPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    JsonSerializer.Serialize(planOutput,new{status="OFFLINE REVIEW PLAN ONLY - NEVER AUTO-EXECUTE",sourceManifestSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifestFile))),offsetUnit="UTF-16 string index as returned by ScriptDom",rules="Verified staging and backup required; run a reviewed batch at a time with stop on first error; check migration ID after each commit; no blind retry or provider bulk-import continuation.",batches=batchPlan},new JsonSerializerOptions{WriteIndented=true});
    Console.WriteLine("PASS "+batchPlan.Count+" batch review entries; no SQL executed.");
}
Console.WriteLine("Offline SQL Server 2025 parser only. Constraint/index review flags still need migration review; no SQL was executed.");return ok?0:1;

static void Check(bool success,string label){if(!success)throw new InvalidOperationException(label);Console.WriteLine("PASS "+label);}
static SyntaxScan Scan(string text){var scan=new SyntaxScan();scan.Parse(text,0);return scan;}

static List<object> PlanBatches(string text,string history,string[] migrations,string file,string digest)
{
    var parser=new TSql170Parser(true);var parsed=parser.Parse(new StringReader(text),out var errors);
    if(errors.Count!=0||parsed is not TSqlScript script||script.Batches.Count!=migrations.Length+1)throw new InvalidOperationException("Expected exactly one history setup batch plus one batch per migration.");
    var table=history=="__EFMigrationsHistory"?@"\[__EFMigrationsHistory\]":history=="__GrowthMigrationsHistory"?@"\[v2\]\.\[__GrowthMigrationsHistory\]":history=="__KafeV3WebMigrationsHistory"?@"\[dbo\]\.\[__KafeV3WebMigrationsHistory\]":throw new InvalidOperationException("Unknown history table.");
    var rows=new List<object>();
    for(var i=0;i<script.Batches.Count;i++){
        var batch=script.Batches[i];var fragment=text.Substring(batch.StartOffset,batch.FragmentLength);
        var inserts=Regex.Matches(fragment,@"INSERT\s+INTO\s+"+table+@"\s*\(\[MigrationId\],\s*\[ProductVersion\]\)\s*VALUES\s*\(N'(?<id>[0-9]{14}_[A-Za-z0-9_]+)'",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(i==0){if(inserts.Count!=0||!fragment.Contains(history,StringComparison.Ordinal))throw new InvalidOperationException("Invalid history bootstrap batch.");}
        else{
            if(inserts.Count!=1||inserts[0].Groups["id"].Value!=migrations[i-1]||
                batch.Statements.FirstOrDefault()is not BeginTransactionStatement||batch.Statements.LastOrDefault()is not CommitTransactionStatement)
                throw new InvalidOperationException("Migration batch history or transaction boundary mismatch: "+migrations[i-1]);
        }
        rows.Add(new{file,fileSha256=digest,history,batch=i+1,migrationId=i==0?null:migrations[i-1],historySetup=i==0,startOffset=batch.StartOffset,length=batch.FragmentLength,sha256=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fragment)))});
    }
    return rows;
}


static string Normalize(string script,string history,string[] migrations,out List<string> modules)
{
    // EF's idempotent output uses column-zero BEGIN/END around one migration operation.
    // Only a standalone CREATE VIEW/TRIGGER body for the expected history and ID is wrapped.
    // The body is parsed as one SQL module first, then its literal round-trip is verified.
    if(history is not ("__EFMigrationsHistory" or "__GrowthMigrationsHistory" or "__KafeV3WebMigrationsHistory"))throw new InvalidOperationException("Unknown migration history.");
    var table=history=="__EFMigrationsHistory"?@"\[__EFMigrationsHistory\]":history=="__GrowthMigrationsHistory"?@"\[v2\]\.\[__GrowthMigrationsHistory\]":@"\[dbo\]\.\[__KafeV3WebMigrationsHistory\]";
    var pattern=@"(?<guard>^IF NOT EXISTS \(\r?\n    SELECT \* FROM "+table+@"\r?\n    WHERE \[MigrationId\] = N'(?<id>[0-9]{14}_[A-Za-z0-9_]+)'\r?\n\)\r?\nBEGIN\r?\n)(?<body>    CREATE (?:TRIGGER|VIEW)\b.*?)(?=^END;\r?$)";
    var fixedModules=new List<string>();
    var transformed=Regex.Replace(script,pattern,match=>{
        var id=match.Groups["id"].Value;if(!migrations.Contains(id,StringComparer.Ordinal))throw new InvalidOperationException("Unexpected module migration ID.");
        var body=match.Groups["body"].Value;var parser=new TSql170Parser(true);
        var parsed=parser.Parse(new StringReader(body),out var errors);
        if(errors.Count!=0||parsed is not TSqlScript definition||definition.Batches.Count!=1||definition.Batches[0].Statements.Count!=1||
            definition.Batches[0].Statements[0] is not (CreateTriggerStatement or CreateViewStatement))throw new InvalidOperationException("Module body must be exactly one valid CREATE VIEW/TRIGGER statement.");
        var label=Regex.Match(body,@"\bCREATE\s+(?:TRIGGER|VIEW)\s+([^\s]+)",RegexOptions.CultureInvariant).Groups[1].Value;
        if(string.IsNullOrEmpty(label))throw new InvalidOperationException("Module name missing.");
        var exec="    EXEC(N'"+body.Replace("'","''",StringComparison.Ordinal)+"');"+(body.EndsWith("\r\n")?"\r\n":"\n");
        var roundTrip=parser.Parse(new StringReader(exec),out var roundErrors);
        if(roundErrors.Count!=0||roundTrip is not TSqlScript result||result.Batches.Count!=1||result.Batches[0].Statements.Count!=1||
            result.Batches[0].Statements[0] is not ExecuteStatement execution||execution.ExecuteSpecification.ExecutableEntity is not ExecutableStringList words||
            words.Strings.Count!=1||words.Strings[0] is not StringLiteral literal||literal.Value!=body)throw new InvalidOperationException("Wrapped body did not round-trip exactly.");
        fixedModules.Add(id+":"+label);return match.Groups["guard"].Value+exec;
    },RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant);
    if(Regex.IsMatch(transformed,@"^    CREATE (?:TRIGGER|VIEW)\b",RegexOptions.Multiline|RegexOptions.CultureInvariant))throw new InvalidOperationException("Unexpected raw module remains; never silently skip.");
    modules=fixedModules;return transformed;
}

sealed class SyntaxScan
{
    public int Batches,Dynamic,ParseErrors,UnknownDynamic,ReviewFlags;
    public List<string> Blocked {get;}=[];
    public bool Safe=>ParseErrors==0&&UnknownDynamic==0&&Blocked.Count==0;
    public void Parse(string text,int depth)
    {
        if(depth>4){UnknownDynamic++;return;}
        // Fail closed on database-level SQL even if a future ScriptDom subtype does not dispatch the base visitor.
        if(Regex.IsMatch(text,@"\b(?:CREATE|ALTER|DROP)\s+DATABASE\b|(?:^|\n)\s*:CONNECT\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            Blocked.Add("Database-level SQL token found (dynamic nesting="+depth+")");
        var parser=new TSql170Parser(initialQuotedIdentifiers:true);
        var tree=parser.Parse(new StringReader(text),out var errors);ParseErrors+=errors.Count;
        foreach(var error in errors.Take(12))Blocked.Add($"parser error line {error.Line}, col {error.Column}, number {error.Number}");
        if(tree is TSqlScript script&&depth==0)Batches+=script.Batches.Count;
        if(errors.Count==0)tree.Accept(new AuditVisitor(this,depth));
    }
    private sealed class AuditVisitor(SyntaxScan scan,int depth):TSqlFragmentVisitor
    {
        private void Reject(TSqlFragment node)=>scan.Blocked.Add(node.GetType().Name+" at line "+node.StartLine+" (dynamic nesting="+depth+")");
        public override void ExplicitVisit(CreateDatabaseStatement node){Reject(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(AlterDatabaseStatement node){Reject(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(DropDatabaseStatement node){Reject(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(UseStatement node){Reject(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(DropTableStatement node){Reject(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(TruncateTableStatement node){Reject(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(DeleteStatement node){Reject(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(DropIndexStatement node){scan.ReviewFlags++;base.ExplicitVisit(node);}
        public override void ExplicitVisit(AlterTableDropTableElementStatement node)
        {
            scan.ReviewFlags++;
            // Column loss is never accepted just because a script was generated by EF.
            if(node.AlterTableDropTableElements.Any(x=>x.TableElementType.ToString()=="Column"))Reject(node);
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(ExecuteStatement node)
        {
            if(node.ExecuteSpecification?.ExecutableEntity is ExecutableStringList strings && strings.Strings.All(x=>x is StringLiteral))
            {
                scan.Dynamic++;
                scan.Parse(string.Concat(strings.Strings.Cast<StringLiteral>().Select(x=>x.Value)),depth+1);
            }
            else scan.UnknownDynamic++;
            base.ExplicitVisit(node);
        }
    }
}
