using System.Text.Json;
using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using P = Kafe2.Infrastructure.Persistence.PendingMarketerProvisioningPolicy;
using O = Kafe2.Infrastructure.Persistence.PendingMarketerProvisioningPolicy.Outcome;

if(!string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(ScopedRoleAssignment).Assembly.Location))),"cbf55c24fe9eb999ed6ead9057cfecd31881deacb0b035f40343ef2c9794456c",StringComparison.OrdinalIgnoreCase)){Console.Error.WriteLine("Wrong reviewed Domain assembly; no tests run.");return 2;}

var actor=Guid.Parse("10000000-0000-4000-8000-000000000001");
var city=Guid.Parse("10000000-0000-4000-8000-000000000002");
var req=Guid.Parse("10000000-0000-4000-8000-000000000003");
var role=Guid.Parse("10000000-0000-4000-8000-000000000004");
var other=Guid.Parse("10000000-0000-4000-8000-000000000005");
var cmd=new P.Command(req,city,"marketer.demo","09000000000",true);
P.Grant Grant(Guid? scopedCity, Guid? branch=null, string key=P.PermissionKey, Guid? user=null, Guid? permissionRole=null) =>
 new(new ScopedRoleAssignment {Id=other,UserId=user??actor,RoleId=role,CityId=scopedCity,BranchId=branch},
     new RolePermission {RoleId=permissionRole??role, PermissionKey=key});
var f=new P.IssueFacts(true,true,true,true,true,actor,true,true,[Grant(city)],true,false,false,false,false,false,false,false,null);
var count=0;
void Check(string name,O expected,P.IssueFacts facts,P.Command? command=null){
 var result=P.DecideIssue(command??cmd,facts);
 if(result!=expected)throw new Exception($"{name}: expected {expected} saw {result}");
 count++;Console.WriteLine("PASS "+name);
}
Check("city",O.IssueRestrictedInvitation,f);
Check("global explicit scope",O.IssueRestrictedInvitation,f with {Grants=[Grant(null)]});
Check("wrong city",O.Forbidden,f with {Grants=[Grant(other)]});
Check("branch-specific",O.Forbidden,f with {Grants=[Grant(null,other)]});
Check("wrong capability",O.Forbidden,f with {Grants=[Grant(city,key:"Roles.AssignMarketer")]});
Check("case mismatch",O.Forbidden,f with {Grants=[Grant(city,key:"roles.provisionmarketer")]});
Check("wrong actor",O.Forbidden,f with {Grants=[Grant(city,user:other)]});
Check("permission-join role mismatch",O.Forbidden,f with {Grants=[Grant(city,permissionRole:other)]});
Check("no grants",O.Forbidden,f with {Grants=[]});
Check("normal profile required",O.Closed,f with {NormalProfile=false});
Check("gate",O.Closed,f with {GateAccepted=false});
Check("https",O.Closed,f with {Https=false});
Check("origin",O.Closed,f with {ExactOrigin=false});
Check("clean request",O.Closed,f with {CleanRequest=false});
Check("MFA",O.Unauthorized,f with {ManagerMfaAuthenticated=false});
Check("recent MFA reauth",O.Unauthorized,f with {FreshManagerReauthentication=false});
Check("missing manager",O.Unauthorized,f with {ActorId=Guid.Empty});
Check("unknown city",O.Forbidden,f with {CityExists=false});
Check("demo city",O.Forbidden,f with {SyntheticCity=true});
Check("self-target",O.Forbidden,f with {SelfTarget=true});
Check("duplicate login",O.Conflict,f with {IdentityLoginExists=true});
Check("duplicate phone",O.Conflict,f with {IdentityPhoneExists=true});
Check("owner invite collision",O.Conflict,f with {PendingOwnerLoginExists=true});
Check("marketer invite login collision",O.Conflict,f with {PendingMarketerLoginExists=true});
Check("marketer invite phone collision",O.Conflict,f with {PendingMarketerPhoneExists=true});
Check("empty request id",O.Invalid,f,cmd with {RequestId=Guid.Empty});
Check("empty city id",O.Invalid,f,cmd with {CityId=Guid.Empty});
Check("confirm false",O.Invalid,f,cmd with {Confirm=false});
Check("confirm missing",O.Invalid,f,cmd with {Confirm=null});
foreach(var login in new string?[]{null,"a","b","abcd ","аdmin","1marketer","marketer\n",new string('A',49)})
 Check("invalid login "+(login?.Length??-1),O.Invalid,f,cmd with {Login=login});
foreach(var mobile in new string?[]{null,"0900000000","+989000000000","۰۹۰۰۰۰۰۰۰۰۰","0900000000 ", "08000000000"})
 Check("invalid phone "+(mobile?.Length??-1),O.Invalid,f,cmd with {Mobile=mobile});
var prior=new P.ExistingInvitation(req,actor,city,"MARKETER.DEMO",true);
Check("replay",O.ReplayWithoutSecret,f with {Prior=prior});
Check("case canonical replay",O.ReplayWithoutSecret,f with {Prior=prior},cmd with {Login="MARKETER.DEMO"});
Check("wrong id replay",O.Conflict,f with {Prior=prior with {RequestId=other}});
Check("wrong actor replay",O.Conflict,f with {Prior=prior with {IssuerId=other}});
Check("wrong city replay",O.Conflict,f with {Prior=prior with {CityId=other}});
Check("changed phone replay",O.Conflict,f with {Prior=prior with {PhoneBindingMatches=false}});
Check("changed login replay",O.Conflict,f with {Prior=prior},cmd with {Login="marketer.other"});
Check("revoked before replay",O.Forbidden,f with {Prior=prior,Grants=[]});
if(P.DecideIssue(null,f)!=O.Invalid)throw new Exception("null command"); count++;
foreach(var extra in new[]{"role","userId","password","permission","global","mfaSecret"}){
 var json=$$"""{"RequestId":"{{req}}","CityId":"{{city}}","Login":"marketer.demo","Mobile":"09000000000","Confirm":true,"{{extra}}":true}""";
 try{JsonSerializer.Deserialize<P.Command>(json);throw new Exception("overpost accepted: "+extra);}
 catch(JsonException){count++;Console.WriteLine("PASS reject unknown "+extra);}
}
if(cmd.ToString().Contains("09000000000")||cmd.ToString().Contains("marketer.demo"))throw new Exception("command ToString leaked");count++;
if(prior.ToString().Contains("MARKETER.DEMO"))throw new Exception("prior ToString leaked");count++;
Console.WriteLine($"PASS {count} cases. Pure C# candidate, not DB or E2E.");
return 0;
