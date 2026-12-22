using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// Contract-only: never opens a database or reads user/runtime configuration.
const string expectedInfra="88b9c78298a480a272755495376ac3d5e30c1194c91ad94354dfdcfa2c4e6d29";
if (Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>new[]{"KAFE2_","ConnectionStrings__","ConnectionStrings:","NormalPortal__","NormalPortal:","IsolatedStage__","IsolatedStage:"}.Any(p=>x.StartsWith(p,StringComparison.OrdinalIgnoreCase))))
{Console.Error.WriteLine("Use a clean fixture process; no runtime connection settings allowed.");return 2;}
var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(KafeDbContext).Assembly.Location))).ToLowerInvariant();
if(hash!=expectedInfra){Console.Error.WriteLine("Expected reviewed Infrastructure assembly.");return 3;}
string? output=args is ["--export-offline",var requested]?requested:null;
if(args is not ["--self-test"]&&output is null){Console.Error.WriteLine("Use --self-test or --export-offline stage-model-<hex>.json");return 2;}
if(output is not null&&(!Regex.IsMatch(output,@"\Astage-model-[a-f0-9]{8,16}\.json\z")||File.Exists(output)||Directory.Exists(output))){Console.Error.WriteLine("Need strictly named fresh contract file.");return 2;}
const string dummy="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1";
using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(dummy).Options);
using var v2=new KafeGrowthDbContext(new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(dummy,x=>x.MigrationsHistoryTable("__GrowthMigrationsHistory","v2")).Options);
using var v3=new KafeRestaurantWebDbContext(new DbContextOptionsBuilder<KafeRestaurantWebDbContext>().UseSqlServer(dummy,x=>x.MigrationsHistoryTable("__KafeV3WebMigrationsHistory","dbo")).Options);
var entries=new List<ContextShape>();
foreach(var (name,db) in new (string,DbContext)[]{("V1",v1),("V2",v2),("V3",v3)})
{
 var model=db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
 var tables=model.Tables.OrderBy(t=>t.Schema??"dbo",StringComparer.Ordinal).ThenBy(t=>t.Name,StringComparer.Ordinal).Select(t=>new TableShape(t.Schema??"dbo",t.Name,t.IsExcludedFromMigrations,
  t.Columns.OrderBy(c=>c.Name,StringComparer.Ordinal).Select(c=>new ColumnShape(c.Name,c.StoreType,c.IsNullable)).ToArray(),
  t.PrimaryKey?.Columns.Select(c=>c.Name).ToArray()??[],
  t.Indexes.OrderBy(i=>i.Name,StringComparer.Ordinal).Select(i=>new IndexShape(i.Name,i.IsUnique,i.Columns.Select(c=>c.Name).ToArray())).ToArray(),
  t.ForeignKeyConstraints.OrderBy(f=>f.Name,StringComparer.Ordinal).Select(f=>new ForeignKeyShape(f.Name,f.Columns.Select(c=>c.Name).ToArray(),f.PrincipalTable.Schema??"dbo",f.PrincipalTable.Name,f.PrincipalColumns.Select(c=>c.Name).ToArray(),f.OnDeleteAction.ToString())).ToArray(),
  t.CheckConstraints.OrderBy(c=>c.Name,StringComparer.Ordinal).Select(c=>c.Name??throw new InvalidOperationException("Unnamed check constraint.")).ToArray())).ToArray();
 var views=model.Views.OrderBy(t=>t.Schema??"dbo",StringComparer.Ordinal).ThenBy(t=>t.Name,StringComparer.Ordinal).Select(t=>new ViewShape(t.Schema??"dbo",t.Name,t.Columns.OrderBy(c=>c.Name,StringComparer.Ordinal).Select(c=>new ColumnShape(c.Name,c.StoreType,c.IsNullable)).ToArray())).ToArray();
 entries.Add(new ContextShape(name,tables,views));
 Console.WriteLine($"{name}: {tables.Length} tables, {tables.Sum(t=>t.Columns.Length)} columns, {tables.Sum(t=>t.Indexes.Length)} indexes, {tables.Sum(t=>t.ForeignKeys.Length)} foreign keys, {tables.Sum(t=>t.Checks.Length)} check constraints; {views.Length} mapped views.");
}
var conflicts=Contract.Compare(entries);
Console.WriteLine($"Shared mappings: {conflicts.SharedTables} tables; {conflicts.Conflicts.Length} type/nullability/PK differences.");
foreach(var x in conflicts.Conflicts) Console.WriteLine("REVIEW "+x);
if(output is not null){using var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write);JsonSerializer.Serialize(stream,new {InfrastructureSha256=hash,ContextContracts=entries,Shared=conflicts,Scope="EF design-time model only; no migration/SQL execution, no actual SQL catalog."},new JsonSerializerOptions{WriteIndented=true});}
else Contract.SelfTest();
return 0;

record ColumnShape(string Name,string StoreType,bool Nullable);
record IndexShape(string Name,bool Unique,string[] Columns);
record ForeignKeyShape(string Name,string[] Columns,string PrincipalSchema,string PrincipalTable,string[] PrincipalColumns,string DeleteAction);
record TableShape(string Schema,string Name,bool ExcludedFromMigrations,ColumnShape[] Columns,string[] PrimaryKey,IndexShape[] Indexes,ForeignKeyShape[] ForeignKeys,string[] Checks);
record ViewShape(string Schema,string Name,ColumnShape[] Columns);
record ContextShape(string Context,TableShape[] Tables,ViewShape[] Views);
record Report(int SharedTables,string[] Conflicts);
static class Contract
{
 public static string Normalize(string type)=>Regex.Replace(type.ToLowerInvariant(),@"\s+","").Replace("numeric(","decimal(") switch {"datetime2(7)"=>"datetime2","datetimeoffset(7)"=>"datetimeoffset","time(7)"=>"time",var x=>x};
 public static Report Compare(IEnumerable<ContextShape> contexts)
 {
  var groups=contexts.SelectMany(c=>c.Tables.Select(t=>(c.Context,Table:t))).GroupBy(x=>(x.Table.Schema,x.Table.Name)).Where(g=>g.Count()>1).ToArray();
  var findings=new List<string>();
  foreach(var g in groups)
  {
   var mapping=g.ToArray();
   for(int a=0;a<mapping.Length;a++)for(int b=a+1;b<mapping.Length;b++){
    var left=mapping[a];var right=mapping[b];var label=$"{g.Key.Schema}.{g.Key.Name} ({left.Context}/{right.Context})";
    if(left.Table.PrimaryKey.Length>0&&right.Table.PrimaryKey.Length>0&&!left.Table.PrimaryKey.SequenceEqual(right.Table.PrimaryKey,StringComparer.Ordinal))findings.Add(label+" primary key differs");
    foreach(var l in left.Table.Columns){var r=right.Table.Columns.SingleOrDefault(x=>x.Name==l.Name);if(r is not null&&(Normalize(l.StoreType)!=Normalize(r.StoreType)||l.Nullable!=r.Nullable))findings.Add($"{label}.{l.Name}: {l.StoreType}/{l.Nullable} vs {r.StoreType}/{r.Nullable}");}
   }
  }
  return new(groups.Length,findings.Order(StringComparer.Ordinal).ToArray());
 }
 public static void SelfTest(){
  int passed=0;void Check(bool ok){if(!ok)throw new Exception("Contract control failed "+passed);passed++;}
  TableShape T(string type,bool nullable=false,string[]? key=null,string table="Test")=>new("dbo",table,false,[new("Id",type,nullable)],key??["Id"],[],[],[]);
  Report C(TableShape a,TableShape b)=>Compare([new("A",[a],[]),new("B",[b],[])]);
  Check(C(T("int"),T("INT")).Conflicts.Length==0);
  Check(C(T("numeric(18, 2)"),T("decimal(18,2)")).Conflicts.Length==0);
  Check(C(T("datetime2"),T("datetime2(7)")).Conflicts.Length==0);
  Check(C(T("nvarchar(64)"),T("nvarchar(128)")).Conflicts.Length==1);
  Check(C(T("int",false),T("int",true)).Conflicts.Length==1);
  Check(C(T("int"),T("int",key:["Different"])).Conflicts.Length==1);
  Check(C(T("int"),T("int",table:"Other")).SharedTables==0);
  Check(C(T("int"),T("bigint",true,key:["Different"])).Conflicts.Length==2);
  Check(C(T("decimal(18,2)"),T("decimal(18,3)")).Conflicts.Length==1);
  Check(C(T("time"),T("time(3)")).Conflicts.Length==1);
  Check(C(T("varbinary(max)"),T("VARBINARY ( MAX )")).Conflicts.Length==0);
  Check(C(T("int"),T("int",key:[])).Conflicts.Length==0);
  Console.WriteLine($"PASS {passed}/{passed} pure shared mapping controls; no SQL.");
 }
}
