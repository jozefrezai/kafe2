using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Kafe2.UnitTests;
public sealed class PendingMarketerProvisionContractTests
{
    private static PendingMarketerProvisionRequest Valid()=>new(Guid.NewGuid(),Guid.NewGuid(),"Marketing-One","+15550109048",true);
    [Fact] public void ClosedAndUniquePlaceholderHasNoCredentialsOrRecipient()
    {
        Assert.False(PendingMarketerProvisionContract.Accepted);
        var input=Valid();var u=PendingMarketerProvisionContract.NewPlaceholder(input)!;
        Assert.NotEmpty(u.Id.ToString());Assert.NotEqual(Guid.Empty,u.Id);
        Assert.Equal("Marketing-One",u.UserName);Assert.Equal("MARKETING-ONE",u.NormalizedUserName);
        Assert.Null(u.PasswordHash);Assert.False(u.TwoFactorEnabled);Assert.Null(u.PhoneNumber);
        Assert.False(u.PhoneNumberConfirmed);Assert.Null(u.Email);Assert.False(u.EmailConfirmed);
        Assert.True(u.LockoutEnabled);Assert.False(string.IsNullOrEmpty(u.SecurityStamp));
        Assert.False(string.IsNullOrEmpty(u.ConcurrencyStamp));Assert.NotEqual(u.Id,PendingMarketerProvisionContract.NewPlaceholder(input)!.Id);
        Assert.DoesNotContain(input.IntendedRecipientPhone!,input.ToString());Assert.DoesNotContain(input.Login!,input.ToString());
    }
    [Theory]
    [InlineData("ab","+15550109048",true)]
    [InlineData(" badName","+15550109048",true)]
    [InlineData("Marketing-One","15550109048",true)]
    [InlineData("Marketing-One","+05550109048",true)]
    [InlineData("Marketing-One","+155۵0109048",true)]
    [InlineData("Marketing-One","+15550109048",false)]
    public void InvalidInputCannotProducePlaceholder(string login,string phone,bool confirmed)
    {
        var command=Valid() with {Login=login,IntendedRecipientPhone=phone,Confirm=confirmed};
        Assert.Null(PendingMarketerProvisionContract.Normalize(command));Assert.Null(PendingMarketerProvisionContract.NewPlaceholder(command));
    }
    [Fact] public void EmptyIdsAndMissingConfirmationRejected()
    {
        var command=Valid();
        Assert.Null(PendingMarketerProvisionContract.NewPlaceholder(command with {RequestId=Guid.Empty}));
        Assert.Null(PendingMarketerProvisionContract.NewPlaceholder(command with {CityId=Guid.Empty}));
        Assert.Null(PendingMarketerProvisionContract.NewPlaceholder(command with {Confirm=null}));
    }
    [Fact] public void UnknownCredentialOrGrantFieldsRejected()
    {
        var obj=JsonSerializer.Serialize(Valid());
        foreach(var field in new[]{"Role","Permission","Password","TotpSecret","PhoneNumberConfirmed","TwoFactorEnabled"})
        {
            var forged=obj[..^1]+",\""+field+"\":\"forged\"}";
            Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<PendingMarketerProvisionRequest>(forged));
        }
    }
    [Fact] public void QueryUsesOnlyExactCityOrGlobalProvisionScopeWithoutOpeningConnection()
    {
        using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").Options);
        var actor=Guid.Parse("11111111-2222-4333-8444-555555555555");
        var sql=PendingMarketerProvisionContract.AuthorizedCities(db,actor).ToQueryString();
        Assert.Contains("COLLATE Latin1_General_100_BIN2",sql);Assert.Contains("DATALENGTH(",sql);
        Assert.Contains("Users.MarketerProvision",sql);Assert.Contains("46",sql);
        Assert.Contains("ScopedRoleAssignments",sql);Assert.Contains("RolePermissions",sql);
        Assert.Contains("[BranchId] IS NULL",sql);Assert.Contains("[CityId] IS NULL",sql);
        Assert.Contains("[CityId]",sql);Assert.Contains("بوشهر نمونه",sql);Assert.Contains(actor.ToString(),sql,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Roles.AssignMarketer",sql);Assert.DoesNotContain("Branch.Admission",sql);
        var master=PendingMarketerProvisionContract.CanonicalRegistrationMaster(db).ToQueryString();
        Assert.Contains("Branch.RegisterMarketer",master);Assert.Contains("COLLATE Latin1_General_100_BIN2",master);Assert.Contains("DATALENGTH(",master);
        Assert.Equal(ConnectionState.Closed,db.Database.GetDbConnection().State);
    }
    [Fact] public void ActivationGrantShapeRejectsGlobalBranchAliasedOrExtraRights()
    {
        var target=Guid.NewGuid();var city=Guid.NewGuid();var tag=$"MarketerProvision.{target:N}.{city:N}";
        var role=new IdentityRole<Guid>{Id=Guid.NewGuid(),Name=tag,NormalizedName=tag.ToUpperInvariant()};
        var p=new RolePermission{RoleId=role.Id,PermissionKey="Branch.RegisterMarketer"};
        var a=new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=target,RoleId=role.Id,CityId=city};
        bool Shape(RolePermission[] ps,ScopedRoleAssignment[] @as,bool identity=false)=>
            PendingMarketerProvisionContract.ActivationGrantShape(target,city,role,ps,@as,identity);
        Assert.True(Shape([p],[a]));Assert.False(Shape([p],[a],true));Assert.False(Shape([], [a]));
        Assert.False(Shape([p,new RolePermission{RoleId=role.Id,PermissionKey="Branch.Admission"}],[a]));
        p.PermissionKey="Branch.RegisterMarketer ";Assert.False(Shape([p],[a]));p.PermissionKey="branch.registermarketer";Assert.False(Shape([p],[a]));p.PermissionKey="Branch.RegisterMarketer";
        a.CityId=null;Assert.False(Shape([p],[a]));a.BranchId=Guid.NewGuid();Assert.False(Shape([p],[a]));a.BranchId=null;
        a.CityId=Guid.NewGuid();Assert.False(Shape([p],[a]));a.CityId=city;
        a.UserId=Guid.NewGuid();Assert.False(Shape([p],[a]));a.UserId=target;
        Assert.False(Shape([p],[a,a]));role.Name="other";Assert.False(Shape([p],[a]));
    }
}
