#!/usr/bin/env python3
import pathlib,sys,re
root=pathlib.Path(sys.argv[1]) if len(sys.argv)>1 else pathlib.Path(__file__).resolve().parents[2]
s=(root/'src/Kafe2.Web/Ui13ManagerAppearance.cs').read_text(); p=(root/'src/Kafe2.Web/Ui13OrganizationPortal.cs').read_text()
n=0
def check(x,name):
 global n
 assert x,name
 n+=1;print('PASS',name)
def part(a,b):return s[s.index(a):s.index(b,s.index(a))]
def sequence(body,tokens,name):
 pos=-1
 for token in tokens:
  pos=body.find(token,pos+1)
  assert pos>=0,(name,token)
 check(True,name)
write=part('private static async Task<IResult> Write(','private static bool Fresh(')
read=part('private static async Task<IResult> ReadSettings(','internal static Task<IResult?> SettingsFence(')
auth='sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct)'
sequence(write,['IsPortalBearer(bearer, OrganizationPortalRole.Manager)','return Results.Unauthorized();','BeginTransactionAsync(IsolationLevel.Serializable, ct)',auth,'MutationAccess(actor, user => CanConfigure(db, user, ct), clock)','if (denied is not null) return denied;','if (surface is null','return Results.BadRequest();','ExecuteSqlInterpolatedAsync','WHERE Surface={surface} AND Revision={revision}','if (changed != 1) return Results.Conflict();','db.Add(new AuditRecord','ActorId = actor!.UserId','await db.SaveChangesAsync(ct)','await Read(db, ct)',auth,'SettingsFence(actor, current, user => CanConfigure(db, user, ct), clock)','if (denied is not null) return denied;','if (!Fresh(actor, clock)) return Results.Unauthorized();','await tx.CommitAsync(ct);','return Results.Ok(View(saved));'],'write from typed auth through final same-session exact grant then commit')
check(write.count(auth)==2,'single captured bearer used twice')
check(write.count('CommitAsync(')==1,'one commit in mutation path')
after=write.split('await tx.CommitAsync(ct);',1)[1]
check(after.strip()=='return Results.Ok(View(saved));\n    }','no postcommit authorization denial')
check('await using var tx' in write,'dispose on precommit denied path')
check('revision is not (>= 0 and < int.MaxValue)' in write and 'Revision=Revision+1' in write,'revision bound and exact increment')
check('reset ? "ResetAppearance" : "SaveAppearance"' in write,'same mutation/action audit routes')
sequence(read,['IsPortalBearer(bearer, OrganizationPortalRole.Manager)','BeginTransactionAsync(IsolationLevel.Serializable, ct)',auth,'MutationAccess(actor, user => CanConfigure(db, user, ct), clock)','await Read(db, ct)',auth,'SettingsFence(actor, current, user => CanConfigure(db, user, ct), clock)','if (denied is not null) return denied;','if (!Fresh(actor, clock)) return Results.Unauthorized();','await tx.CommitAsync(ct);','if (!Fresh(actor, clock)) return Results.Unauthorized();','return Results.Ok(new { settings });'],'read-only settings same fence and postcommit expiry')
check('ExecuteSqlInterpolatedAsync' not in read and 'SaveChangesAsync' not in read,'settings read no DML')
check('manager.MapPost("/appearance/save"' in s and 'manager.MapPost("/appearance/reset"' in s and s.count('return await Write(db, sessions, http.Request.Cookies[managerCookie]')==2,'save/reset share fenced writer')
check('if (role == OrganizationPortalRole.Manager) Ui13ManagerAppearance.Map(area, cookie);' in p,'only manager normal route maps')
check('private const string AppearancePermission = "Content.Publish";' in s and 'assignment.CityId == null && assignment.BranchId == null' in s,'global exact required grant')
print(f'TOTAL {n} source-order assertions; not SQL execution or runtime transaction proof')
