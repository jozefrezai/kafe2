using Microsoft.SqlServer.TransactSql.ScriptDom;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// Supplemental name inventory of reviewed V1/V2 DDL: includes SQL-only tables/views/triggers
// not present in the EF model. Does not execute SQL, validate runtime object definitions, or
// claim a full migration semantics audit. Drop constraints/indexes are tracked separately.
if(args is ["--self-test"]){Catalog.SelfTest();return 0;}
if(args is not ["--export-offline",var v1,var v2,var output]||Path.GetFileName(v1)!="01-V1.sql"||Path.GetFileName(v2)!="02-V2.sql"||!Regex.IsMatch(output,@"\Astage-v12-[a-f0-9]{8,16}\.json\z")||File.Exists(output)||Directory.Exists(output))return 2;
string[] hashes=["fe62ebd0aa8aa6ac1d1d1fcb6fe5da32d8c455c8704561bdc4b947aba80fa3e3","b771c90d91d1f49ea099b65f9a7ea63ee998d63daabcdcc42fe946b739fd839e"];
string[] paths=[v1,v2];var cat=new Catalog();
for(int i=0;i<paths.Length;i++){
 var b=File.ReadAllBytes(paths[i]);if(Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant()!=hashes[i])return 3;
 cat.Parse(System.Text.Encoding.UTF8.GetString(b),0);
}
using(var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(f,new{SqlSha256=hashes,cat.Batches,cat.Dynamic,Tables=cat.Tables.ToDictionary(x=>x.Key,x=>x.Value.Order(StringComparer.Ordinal).ToArray(),StringComparer.Ordinal),cat.Views,cat.Triggers,cat.DroppedIndexCount,cat.DroppedConstraintCount,Scope="Offline reviewed AST names only, not executed or verified actual schema"},new JsonSerializerOptions{WriteIndented=true});
Console.WriteLine($"PASS V1/V2: {cat.Batches} batches, {cat.Dynamic} literal calls; {cat.Tables.Count} tables, {cat.Tables.Sum(t=>t.Value.Count)} columns, {cat.Views.Count} views, {cat.Triggers.Count} triggers, {cat.DroppedIndexCount} dropped index statements, {cat.DroppedConstraintCount} dropped constraint statements; no SQL executed.");return 0;

sealed class Catalog
{
 public int Batches,Dynamic,DroppedIndexCount,DroppedConstraintCount;
 public SortedDictionary<string,HashSet<string>> Tables{get;}=new(StringComparer.Ordinal);
 public SortedSet<string> Views{get;}=new(StringComparer.Ordinal);
 public SortedSet<string> Triggers{get;}=new(StringComparer.Ordinal);
 public void Parse(string sql,int depth){if(depth>4)throw new InvalidOperationException("Excess dynamic depth.");var p=new TSql170Parser(true);var tree=p.Parse(new StringReader(sql),out var errors);if(errors.Count!=0||tree is not TSqlScript script)throw new InvalidOperationException("Parser rejected SQL.");if(depth==0)Batches+=script.Batches.Count;tree.Accept(new Visitor(this,depth));}
 public static void SelfTest(){int n=0;void Check(bool ok){if(!ok)throw new Exception("Control failure");n++;}Catalog Get(string s){var c=new Catalog();c.Parse(s,0);return c;}void Reject(string s){try{Get(s);throw new Exception("Unexpected acceptance");}catch(InvalidOperationException){n++;}}
  var x=Get("CREATE TABLE [T]([Id] int); ALTER TABLE dbo.T ADD [Extra] int; EXEC(N'CREATE VIEW dbo.V AS SELECT 1 AS Id;');");Check(x.Tables["dbo.T"].SetEquals(new[]{"Id","Extra"})&&x.Views.Contains("dbo.V")&&x.Dynamic==1);
  Check(Get("EXEC(N'CREATE TRIGGER dbo.TR ON dbo.T AFTER UPDATE AS SELECT 1;');").Triggers.Contains("dbo.TR"));
  Check(Get("CREATE TABLE dbo.T(Id int); ALTER TABLE dbo.T DROP CONSTRAINT CK_T; DROP INDEX IX_T ON dbo.T;").DroppedIndexCount==1);
  Reject("CREATE TABLE dbo.T(Id int); ALTER TABLE dbo.T DROP COLUMN Id;");Reject("ALTER TABLE dbo.T ADD Id int;");Reject("CREATE TABLE dbo.T(Id int); ALTER TABLE dbo.T ADD Id int;");Reject("CREATE TABLE remote.dbo.T(Id int);");Reject("CREATE TABLE dbo.T(Id int); DROP TABLE dbo.T;");Reject("EXEC(@q);");Reject("CREATE DATABASE fake;");Reject("CREATE TABLE dbo.T(Id int; ");Reject("CREATE TABLE dbo.T(Id int); CREATE TABLE dbo.T(Id int);");Console.WriteLine($"PASS {n}/{n} offline name inventory controls");
 }
 private sealed class Visitor(Catalog c,int depth):TSqlFragmentVisitor{
  static string Name(SchemaObjectName s)=>s.Identifiers.Count switch {1=>"dbo."+s.Identifiers[0].Value,2=>string.Join(".",s.Identifiers.Select(x=>x.Value)),_=>throw new InvalidOperationException("Unexpected multi-part target")};
  static void Add(HashSet<string> target,IEnumerable<ColumnDefinition> cols){foreach(var q in cols)if(!target.Add(q.ColumnIdentifier.Value))throw new InvalidOperationException("Duplicate DDL column");}
  public override void ExplicitVisit(CreateTableStatement n){var t=Name(n.SchemaObjectName);if(c.Tables.ContainsKey(t))throw new InvalidOperationException("Duplicate CREATE table "+t);var set=new HashSet<string>(StringComparer.Ordinal);Add(set,n.Definition.ColumnDefinitions);c.Tables.Add(t,set);base.ExplicitVisit(n);}
  public override void ExplicitVisit(AlterTableAddTableElementStatement n){var t=Name(n.SchemaObjectName);if(!c.Tables.TryGetValue(t,out var cols))throw new InvalidOperationException("ALTER unknown table "+t);Add(cols,n.Definition.ColumnDefinitions);base.ExplicitVisit(n);}
  public override void ExplicitVisit(AlterTableDropTableElementStatement n){if(n.AlterTableDropTableElements.Any(x=>x.TableElementType.ToString()=="Column"))throw new InvalidOperationException("Unmodeled dropped column.");c.DroppedConstraintCount++;base.ExplicitVisit(n);}
  public override void ExplicitVisit(AlterTableAlterColumnStatement n){if(!c.Tables.ContainsKey(Name(n.SchemaObjectName)))throw new InvalidOperationException("Alter unknown table");base.ExplicitVisit(n);}
  public override void ExplicitVisit(DropIndexStatement n){c.DroppedIndexCount++;base.ExplicitVisit(n);}
  public override void ExplicitVisit(CreateViewStatement n){if(!c.Views.Add(Name(n.SchemaObjectName)))throw new InvalidOperationException("Duplicate view");base.ExplicitVisit(n);}
  public override void ExplicitVisit(CreateTriggerStatement n){if(!c.Triggers.Add(Name(n.Name)))throw new InvalidOperationException("Duplicate trigger");base.ExplicitVisit(n);}
  public override void ExplicitVisit(ExecuteStatement n){if(n.ExecuteSpecification?.ExecutableEntity is ExecutableStringList words&&words.Strings.All(x=>x is StringLiteral)){c.Dynamic++;c.Parse(string.Concat(words.Strings.Cast<StringLiteral>().Select(x=>x.Value)),depth+1);}else throw new InvalidOperationException("Unreviewed dynamic execution");base.ExplicitVisit(n);}
  public override void ExplicitVisit(DropTableStatement n)=>throw new InvalidOperationException("DROP TABLE not modeled");
  public override void ExplicitVisit(CreateDatabaseStatement n)=>throw new InvalidOperationException("Database change forbidden");
  public override void ExplicitVisit(AlterDatabaseStatement n)=>throw new InvalidOperationException("Database change forbidden");
  public override void ExplicitVisit(DropDatabaseStatement n)=>throw new InvalidOperationException("Database change forbidden");
  public override void ExplicitVisit(UseStatement n)=>throw new InvalidOperationException("Database change forbidden");
 }
}
