using Microsoft.SqlServer.TransactSql.ScriptDom;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// Offline AST inventory of exact V3 SQL; this is not execution or schema acceptance.
if(args is ["--parse-catalog-query",var query]&&Path.GetFileName(query)=="StageSchemaMetadata.sql"){
 var b=File.ReadAllBytes(query);if(Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant()!="2187958a840b11075976fd35a8ff29aa6ae869f0503a593211c9b3fae63370a2")return 3;
 var parser=new TSql170Parser(true);var tree=parser.Parse(new StringReader(System.Text.Encoding.UTF8.GetString(b)),out var errors);
 if(errors.Count!=0||tree is not TSqlScript script||script.Batches.Count!=1||script.Batches[0].Statements.Count!=1||script.Batches[0].Statements[0] is not SelectStatement){Console.Error.WriteLine("Catalog SQL is not a single valid reviewed SELECT.");return 4;}
 Console.WriteLine("PASS pinned metadata SELECT parses as one read-only statement; no SQL execution.");return 0;
}
if(args is ["--self-test"]){Inventory.SelfTest();return 0;}
if(args is not ["--export-offline",var input,var output]||Path.GetFileName(input)!="03-V3.sql"||!Regex.IsMatch(output,@"\Astage-v3-[a-f0-9]{8,16}\.json\z")||File.Exists(output)||Directory.Exists(output))return 2;
const string expected="0d32a0465ebd610dd22798ed70bd08cf9895dad9a68dccd7313c7e4c69e01df3";
var bytes=File.ReadAllBytes(input);var hash=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();if(hash!=expected){Console.Error.WriteLine("Wrong reviewed V3 SQL digest.");return 3;}
var inventory=new Inventory();inventory.Parse(System.Text.Encoding.UTF8.GetString(bytes),0);inventory.Validate();
using(var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(f,new{SqlSha256=hash,inventory.Batches,inventory.Dynamic,inventory.Tables,inventory.Views,inventory.Triggers,inventory.Indexes,inventory.AlterColumns,inventory.AlterConstraints,Status="OFFLINE AST REVIEW ONLY; no database execution."},new JsonSerializerOptions{WriteIndented=true});
Console.WriteLine($"PASS V3: {inventory.Batches} batches, {inventory.Dynamic} literal dynamic calls, {inventory.Tables.Count} CREATE TABLE incl history, {inventory.Views.Count} views, {inventory.Triggers.Count} triggers, {inventory.Indexes.Count} explicit indexes, {inventory.AlterColumns.Count} ALTER ADD columns, {inventory.AlterConstraints.Count} ALTER ADD constraints; no SQL executed.");return 0;

record Table(string Name,string[] Columns,string[] NamedConstraints);
record Index(string Name,string Table,bool Unique);
record Alter(string Table,string Name);
sealed class Inventory
{
 public int Batches,Dynamic;
 public List<Table> Tables{get;}=[];
 public List<string> Views{get;}=[];
 public List<string> Triggers{get;}=[];
 public List<Index> Indexes{get;}=[];
 public List<Alter> AlterColumns{get;}=[];
 public List<Alter> AlterConstraints{get;}=[];
 public void Parse(string sql,int depth){if(depth>4)throw new InvalidOperationException("Excess dynamic depth.");var p=new TSql170Parser(true);var tree=p.Parse(new StringReader(sql),out var errors);if(errors.Count!=0||tree is not TSqlScript script)throw new InvalidOperationException("SQL parser error.");if(depth==0)Batches=script.Batches.Count;tree.Accept(new Visitor(this,depth));}
 public void Validate(){
  static bool Unique(IEnumerable<string> names)=>names.Distinct(StringComparer.OrdinalIgnoreCase).Count()==names.Count();
  if(!Unique(Tables.Select(t=>t.Name))||!Unique(Views)||!Unique(Triggers)||!Unique(Indexes.Select(x=>x.Table+"/"+x.Name))||!Unique(AlterColumns.Select(x=>x.Table+"/"+x.Name))||!Unique(AlterConstraints.Select(x=>x.Table+"/"+x.Name)))throw new InvalidOperationException("Duplicate DDL target needs review.");
  var known=Tables.Select(t=>t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
  if(Indexes.Any(x=>!known.Contains(x.Table))||AlterColumns.Any(x=>!known.Contains(x.Table))||AlterConstraints.Any(x=>!known.Contains(x.Table)))throw new InvalidOperationException("DDL references a table outside the V3 inventory.");
  if(AlterColumns.Any(x=>Tables.Single(t=>t.Name.Equals(x.Table,StringComparison.OrdinalIgnoreCase)).Columns.Contains(x.Name,StringComparer.OrdinalIgnoreCase)))throw new InvalidOperationException("ALTER adds an existing column.");
 }
 public static void SelfTest(){int passes=0;void Check(bool ok){if(!ok)throw new Exception("Control failed");passes++;}
  Inventory Get(string sql){var x=new Inventory();x.Parse(sql,0);x.Validate();return x;}
  void Reject(string sql){try{Get(sql);throw new Exception("Accepted unsupported DDL");}catch(InvalidOperationException){passes++;}}
  var a=Get("CREATE TABLE v3.T(Id int NOT NULL, CONSTRAINT PK_T PRIMARY KEY(Id)); CREATE UNIQUE INDEX IX_T ON v3.T(Id); ALTER TABLE v3.T ADD Extra int NULL; ALTER TABLE v3.T ADD CONSTRAINT CK_T CHECK(Extra>0);");
  Check(a.Tables.Single().Columns.SequenceEqual(new[]{"Id"})&&a.Tables.Single().NamedConstraints.Single()=="PK_T");
  Check(a.Indexes.Single().Unique&&a.AlterColumns.Single().Name=="Extra"&&a.AlterConstraints.Single().Name=="CK_T");
  var b=Get("EXEC(N'CREATE VIEW v3.V AS SELECT 1 AS Id;'); EXEC(N'CREATE TRIGGER v3.TR ON v3.T AFTER INSERT AS SELECT 1;');");Check(b.Dynamic==2&&b.Views.Single()=="v3.V"&&b.Triggers.Single()=="v3.TR");
  Reject("CREATE TABLE v3.T(Id int; ");Reject("EXEC(@sql);");Reject("DROP TABLE v3.T;");Reject("CREATE TABLE v3.T(Id int); CREATE TABLE v3.T(Id int);");Reject("CREATE INDEX IX_X ON v3.Missing(Id);");Reject("CREATE TABLE v3.T(Id int); ALTER TABLE v3.T ADD Id int;");Reject("ALTER TABLE v3.T DROP COLUMN Id;");Reject("CREATE DATABASE fake;");
  Console.WriteLine($"PASS {passes}/{passes} offline V3 inventory controls.");
 }
 private sealed class Visitor(Inventory scan,int depth):TSqlFragmentVisitor
 {
  static string Name(SchemaObjectName n){if(n.Identifiers.Count!=2)throw new InvalidOperationException("Require precisely named schema object.");return string.Join(".",n.Identifiers.Select(x=>x.Value));}
  static string[] Names(IEnumerable<ConstraintDefinition> nodes)=>nodes.Where(x=>x.ConstraintIdentifier!=null).Select(x=>x.ConstraintIdentifier.Value).ToArray();
  public override void ExplicitVisit(CreateTableStatement n){scan.Tables.Add(new Table(Name(n.SchemaObjectName),n.Definition.ColumnDefinitions.Select(c=>c.ColumnIdentifier.Value).ToArray(),Names(n.Definition.TableConstraints.Concat(n.Definition.ColumnDefinitions.SelectMany(c=>c.Constraints)))));base.ExplicitVisit(n);}
  public override void ExplicitVisit(CreateViewStatement n){scan.Views.Add(Name(n.SchemaObjectName));base.ExplicitVisit(n);}
  public override void ExplicitVisit(CreateTriggerStatement n){scan.Triggers.Add(Name(n.Name));base.ExplicitVisit(n);}
  public override void ExplicitVisit(CreateIndexStatement n){scan.Indexes.Add(new Index(n.Name.Value,Name(n.OnName),n.Unique));base.ExplicitVisit(n);}
  public override void ExplicitVisit(AlterTableAddTableElementStatement n){var t=Name(n.SchemaObjectName);scan.AlterColumns.AddRange(n.Definition.ColumnDefinitions.Select(c=>new Alter(t,c.ColumnIdentifier.Value)));scan.AlterConstraints.AddRange(Names(n.Definition.TableConstraints.Concat(n.Definition.ColumnDefinitions.SelectMany(c=>c.Constraints))).Select(c=>new Alter(t,c)));base.ExplicitVisit(n);}
  public override void ExplicitVisit(ExecuteStatement n){if(n.ExecuteSpecification?.ExecutableEntity is ExecutableStringList words && words.Strings.All(x=>x is StringLiteral)){scan.Dynamic++;scan.Parse(string.Concat(words.Strings.Cast<StringLiteral>().Select(x=>x.Value)),depth+1);}else throw new InvalidOperationException("Unresolved dynamic execution.");base.ExplicitVisit(n);}
  public override void ExplicitVisit(DropTableStatement n)=>throw new InvalidOperationException("DROP TABLE not modeled.");
  public override void ExplicitVisit(DropIndexStatement n)=>throw new InvalidOperationException("DROP INDEX not modeled.");
  public override void ExplicitVisit(AlterTableDropTableElementStatement n)=>throw new InvalidOperationException("DROP ELEMENT not modeled.");
  public override void ExplicitVisit(AlterTableAlterColumnStatement n)=>throw new InvalidOperationException("ALTER COLUMN not modeled.");
  public override void ExplicitVisit(CreateDatabaseStatement n)=>throw new InvalidOperationException("Database change not permitted.");
  public override void ExplicitVisit(DropDatabaseStatement n)=>throw new InvalidOperationException("Database change not permitted.");
  public override void ExplicitVisit(AlterDatabaseStatement n)=>throw new InvalidOperationException("Database change not permitted.");
  public override void ExplicitVisit(UseStatement n)=>throw new InvalidOperationException("Database change not permitted.");
 }
}
