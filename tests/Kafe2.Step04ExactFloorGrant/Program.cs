using System.Reflection;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
var actor=Guid.NewGuid();var roleId=Guid.NewGuid();var assignment=new ScopedRoleAssignment{Id=Guid.NewGuid(),RoleId=roleId,UserId=actor};
var permission=new RolePermission{RoleId=roleId,PermissionKey=GlobalOfferFloor.Permission};
int n=0;void Need(bool check,string label){if(!check)throw new Exception(label);Console.WriteLine("PASS "+label);n++;}
await using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=NeverConnect_OfflineProof;Integrated Security=true;Connect Timeout=1").Options);
var store=new GlobalOfferFloorStore(db,TimeProvider.System);
var query=(IQueryable)typeof(GlobalOfferFloorStore).GetMethod("ExactGlobalGrants",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(store,new object[]{actor})!;
var sql=query.ToQueryString();
Need(sql.Contains("COLLATE Latin1_General_100_BIN2",StringComparison.Ordinal),"exact SQL collation");
Need(sql.Contains("DATALENGTH",StringComparison.OrdinalIgnoreCase),"exact byte length SQL");
Need(sql.Contains("Offers.Policy",StringComparison.Ordinal),"canonical permission key");
Need(sql.Contains("[CityId] IS NULL",StringComparison.Ordinal)&&sql.Contains("[BranchId] IS NULL",StringComparison.Ordinal),"only global grant");
Need(sql.Contains(actor.ToString(),StringComparison.OrdinalIgnoreCase),"exact actor parameter");
Need(!await store.HasExactGlobalGrantAsync(Guid.Empty),"empty actor refused without SQL");
Need(db.Database.GetDbConnection().State==System.Data.ConnectionState.Closed,"translation without SQL connection");
var initial=GlobalOfferFloor.Initial;Need(initial.MinimumBasisPoints==1000,"configured initial floor 10 percent");
foreach(var (value,expected) in new[]{(0.01m,1),(10m,1000),(10.01m,1001),(99.99m,9999),(100m,10000)})
{
 var p=initial.Plan(actor,OrganizationPortalRole.Manager,assignment,permission,0,value);
 Need(expected==1000?p.Result==FloorChange.Unchanged:p.Result==FloorChange.Append&&p.Next?.MinimumBasisPoints==expected,$"allowed floor {value}");
}
foreach(var value in new[]{0m,-1m,100.01m,10.001m})
 Need(initial.Plan(actor,OrganizationPortalRole.Manager,assignment,permission,0,value).Result==FloorChange.Invalid,$"invalid floor {value}");
foreach(var key in new[]{"offers.policy","Offers.Policy ","Offers.Review"})
 Need(initial.Plan(actor,OrganizationPortalRole.Manager,assignment,new RolePermission{RoleId=roleId,PermissionKey=key},0,12m).Result==FloorChange.Forbidden,$"domain refuses alias {key}");
foreach(var role in new[]{OrganizationPortalRole.Owner,OrganizationPortalRole.Marketer})
 Need(initial.Plan(actor,role,assignment,permission,0,12m).Result==FloorChange.Forbidden,$"refuses {role}");
assignment.CityId=Guid.NewGuid();Need(initial.Plan(actor,OrganizationPortalRole.Manager,assignment,permission,0,12m).Result==FloorChange.Forbidden,"refuses city scope");
assignment.CityId=null;assignment.BranchId=Guid.NewGuid();Need(initial.Plan(actor,OrganizationPortalRole.Manager,assignment,permission,0,12m).Result==FloorChange.Forbidden,"refuses branch scope");
Need(db.Database.GetDbConnection().State==System.Data.ConnectionState.Closed,"no actual database");
Console.WriteLine($"PASS {n} controls; no real SQL");
