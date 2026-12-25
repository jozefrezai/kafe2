using System.Reflection;
using System.Text.Json;
using Kafe2.Domain;

// Exact compiled View over synthetic stored settings: no DB, HTTP auth or provider.
var type=Assembly.Load("Kafe2.Web").GetType("Kafe2.Web.Ui13ManagerAppearance",true)!;
var stored=type.GetNestedType("Stored",BindingFlags.NonPublic)!;
var view=type.GetMethod("View",BindingFlags.NonPublic|BindingFlags.Static)!;
var ctor=stored.GetConstructors(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).Single(c=>c.GetParameters().Length==17);
var ids=AppearancePalettes.Available.Select(p=>p.Id).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
if(ids.Length!=9)throw new InvalidOperationException("Review palette test matrix for changed catalog");
var presets=ids.Prepend("base").ToArray();var rows=new List<object>();
foreach(var surface in new[]{"manager","marketer","owner","customer"})
for(int i=0;i<presets.Length;i++){
 var args2=new object[]{surface,ids[i%ids.Length],i,i%2==0?"standard":"spacious",new[]{"standard","soft","flat"}[i%3],i%2==0?"vazir":"system",i%2==0?"standard":"large",new[]{"none","motion","glass","both"}[i%4],new[]{"standard","welcome","bushehr"}[i%3],i%2==0?"standard":"monogram",new[]{"none","coast","coffee"}[i%3],i%2==0?"standard":"cup",presets[i],presets[(i+3)%presets.Length],presets[(i+1)%presets.Length],presets[(i+5)%presets.Length],presets[(i+7)%presets.Length]};
 rows.Add(view.Invoke(null,new[]{ctor.Invoke(args2)})!);
}
Console.WriteLine(JsonSerializer.Serialize(rows,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
