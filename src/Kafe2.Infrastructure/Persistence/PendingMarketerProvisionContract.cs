using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
namespace Kafe2.Infrastructure.Persistence;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PendingMarketerProvisionRequest(Guid RequestId, Guid CityId, string? Login,
    string? IntendedRecipientPhone, bool? Confirm)
{
    public override string ToString()=>nameof(PendingMarketerProvisionRequest);
}

// Contract-only: no persistence, invitation delivery, credential proof, or portal route.
public static class PendingMarketerProvisionContract
{
    public static bool Accepted => false;
    public const string ProvisionPermission="Users.MarketerProvision";
    public const string RegisterPermission="Branch.RegisterMarketer";
    private const string Exact="Latin1_General_100_BIN2";
    public static string? Normalize(PendingMarketerProvisionRequest input)
    {
        if(input.RequestId==Guid.Empty||input.CityId==Guid.Empty||input.Confirm is not true||
            input.IntendedRecipientPhone is not {Length:>=10 and <=16} phone||phone[0]!='+'||
            phone[1] is <'1' or >'9'||!phone.Skip(2).All(char.IsAsciiDigit))return null;
        return CafeOwnerEnrollmentCredentials.NormalizeLogin(input.Login);
    }
    public static IQueryable<Guid> AuthorizedCities(KafeDbContext db,Guid actor) =>
        from c in db.Cities.AsNoTracking()
        where actor!=Guid.Empty&&c.Name!="بوشهر نمونه"&&(
          from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
          join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
          where a.UserId==actor&&a.BranchId==null&&(a.CityId==null||a.CityId==c.Id)&&
            EF.Functions.Collate(g.PermissionKey,Exact)==ProvisionPermission&&
            EF.Functions.DataLength(g.PermissionKey)==ProvisionPermission.Length*2
          select a.Id).Any()
        select c.Id;
    public static IQueryable<Permission> CanonicalRegistrationMaster(KafeDbContext db)=>
        db.Set<Permission>().AsNoTracking().Where(p=>EF.Functions.Collate(p.Key,Exact)==RegisterPermission&&
            EF.Functions.DataLength(p.Key)==RegisterPermission.Length*2);
    // In-memory only; the future writer must reserve both username namespaces atomically.
    public static KafeUser? NewPlaceholder(PendingMarketerProvisionRequest input)
    {
        var name=Normalize(input);if(name is null)return null;
        return new KafeUser{Id=Guid.NewGuid(),UserName=input.Login,NormalizedUserName=name,
          LockoutEnabled=true,PhoneNumberConfirmed=false,TwoFactorEnabled=false,
          SecurityStamp=Guid.NewGuid().ToString("N"),ConcurrencyStamp=Guid.NewGuid().ToString("N")};
    }
    // Validate AFTER claimant-bound phone+password+TOTP proof only; this never grants anything.
    public static bool ActivationGrantShape(Guid target,Guid city,IdentityRole<Guid> role,
        RolePermission[] permissions,ScopedRoleAssignment[] assignments,bool hasIdentityRole)
    {
        var tag=$"MarketerProvision.{target:N}.{city:N}";
        return target!=Guid.Empty&&city!=Guid.Empty&&role.Id!=Guid.Empty&&role.Name==tag&&
            role.NormalizedName==tag.ToUpperInvariant()&&!hasIdentityRole&&
            permissions is [var p]&&p.RoleId==role.Id&&p.PermissionKey==RegisterPermission&&
            assignments is [var a]&&a.Id!=Guid.Empty&&a.UserId==target&&a.RoleId==role.Id&&a.BranchId==null&&a.CityId==city;
    }
}
