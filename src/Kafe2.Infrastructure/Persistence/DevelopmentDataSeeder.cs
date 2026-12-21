using Kafe2.Domain.Business;
using Kafe2.Domain.Identity;
using Kafe2.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed class DevelopmentDataSeeder(
    Kafe2DbContext db,
    UserManager<ApplicationUser> users,
    RoleManager<ApplicationRole> roles)
{
    private static readonly (string Key, string Description)[] Permissions =
    [
        ("branch.read", "مشاهدهٔ شعبه"),
        ("branch.manage", "مدیریت اطلاعات شعبه"),
        ("reservation.read", "مشاهدهٔ رزروهای شعبه"),
        ("finance.read", "مشاهدهٔ گزارش مالی")
    ];

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (!await db.Database.CanConnectAsync(cancellationToken))
        {
            throw new InvalidOperationException("پایگاه داده در دسترس نیست؛ ابتدا migrationها را روی پایگاه توسعه اجرا کنید.");
        }

        var roleMap = new Dictionary<string, ApplicationRole>(StringComparer.Ordinal);
        foreach (var roleName in new[] { "Customer", "BusinessOwner", "Marketer", "Administrator", "SuperAdministrator" })
        {
            var role = await roles.FindByNameAsync(roleName);
            if (role is null)
            {
                role = new ApplicationRole { Name = roleName };
                var result = await roles.CreateAsync(role);
                if (!result.Succeeded)
                {
                    throw new InvalidOperationException($"ساخت نقش آزمایشی {roleName} ناموفق بود.");
                }
            }
            roleMap.Add(roleName, role);
        }

        var userMap = new Dictionary<string, ApplicationUser>(StringComparer.Ordinal);
        foreach (var (email, roleName, displayName) in new[]
                 {
                     ("owner-1@kafe2.invalid", "BusinessOwner", "مالک آزمایشی یک"),
                     ("owner-2@kafe2.invalid", "BusinessOwner", "مالک آزمایشی دو"),
                     ("customer-1@kafe2.invalid", "Customer", "مشتری آزمایشی یک"),
                     ("customer-2@kafe2.invalid", "Customer", "مشتری آزمایشی دو"),
                     ("manager-limited@kafe2.invalid", "Administrator", "مدیر محدود آزمایشی")
                 })
        {
            var user = await users.FindByEmailAsync(email);
            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = email,
                    Email = email,
                    EmailConfirmed = false,
                    LockoutEnabled = true
                };
                var created = await users.CreateAsync(user);
                if (!created.Succeeded)
                {
                    throw new InvalidOperationException($"ساخت کاربر ساختگی {email} ناموفق بود.");
                }
            }

            if (!await users.IsInRoleAsync(user, roleName))
            {
                var assigned = await users.AddToRoleAsync(user, roleName);
                if (!assigned.Succeeded)
                {
                    throw new InvalidOperationException($"تخصیص نقش آزمایشی {roleName} ناموفق بود.");
                }
            }

            if (!await db.UserProfiles.AnyAsync(profile => profile.UserId == user.Id, cancellationToken))
            {
                db.UserProfiles.Add(new UserProfile { UserId = user.Id, DisplayName = displayName });
            }
            userMap.Add(email, user);
        }

        foreach (var (key, description) in Permissions)
        {
            if (!await db.Permissions.AnyAsync(permission => permission.Key == key, cancellationToken))
            {
                db.Permissions.Add(new Permission { Key = key, Description = description });
            }
        }
        await db.SaveChangesAsync(cancellationToken);

        var city = await db.Cities.SingleOrDefaultAsync(city => city.Name == "بوشهر", cancellationToken);
        if (city is null)
        {
            city = new City { Name = "بوشهر", TimeZoneId = "Asia/Tehran" };
            db.Cities.Add(city);
            await db.SaveChangesAsync(cancellationToken);
        }

        var firstBusiness = await FindOrCreateBusinessAsync("کافهٔ نمونه ساحلی", BusinessType.Cafe,
            userMap["owner-1@kafe2.invalid"].Id, cancellationToken);
        var secondBusiness = await FindOrCreateBusinessAsync("رستوران نمونه بازار", BusinessType.Restaurant,
            userMap["owner-2@kafe2.invalid"].Id, cancellationToken);

        await EnsureOwnerAsync(firstBusiness.Id, userMap["owner-1@kafe2.invalid"].Id, cancellationToken);
        await EnsureOwnerAsync(secondBusiness.Id, userMap["owner-2@kafe2.invalid"].Id, cancellationToken);

        var firstBranch = await FindOrCreateBranchAsync(firstBusiness.Id, city.Id, "شعبه ساحل", "خیابان ساحلی، بوشهر", 28.9684m, 50.8385m, cancellationToken);
        await FindOrCreateBranchAsync(firstBusiness.Id, city.Id, "شعبه مرکز", "خیابان امام، بوشهر", 28.9712m, 50.8358m, cancellationToken);
        await FindOrCreateBranchAsync(secondBusiness.Id, city.Id, "شعبه بازار", "بازار قدیم، بوشهر", 28.9700m, 50.8401m, cancellationToken);

        var manager = userMap["manager-limited@kafe2.invalid"];
        var branchRead = await db.Permissions.SingleAsync(permission => permission.Key == "branch.read", cancellationToken);
        if (!await db.UserPermissionScopes.AnyAsync(scope => scope.UserId == manager.Id &&
                scope.PermissionId == branchRead.Id && scope.ScopeType == AccessScopeType.Branch && scope.ScopeId == firstBranch.Id,
                cancellationToken))
        {
            db.UserPermissionScopes.Add(new UserPermissionScope
            {
                UserId = manager.Id,
                PermissionId = branchRead.Id,
                ScopeType = AccessScopeType.Branch,
                ScopeId = firstBranch.Id
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Business> FindOrCreateBusinessAsync(
        string name,
        BusinessType type,
        Guid creatorUserId,
        CancellationToken cancellationToken)
    {
        var business = await db.Businesses.SingleOrDefaultAsync(item => item.Name == name, cancellationToken);
        if (business is not null)
        {
            return business;
        }

        business = new Business { Name = name, Type = type, CreatedByUserId = creatorUserId, Status = BusinessStatus.Active };
        db.Businesses.Add(business);
        await db.SaveChangesAsync(cancellationToken);
        return business;
    }

    private async Task EnsureOwnerAsync(Guid businessId, Guid userId, CancellationToken cancellationToken)
    {
        if (!await db.BusinessOwners.AnyAsync(owner => owner.BusinessId == businessId && owner.OwnerUserId == userId, cancellationToken))
        {
            db.BusinessOwners.Add(new BusinessOwner { BusinessId = businessId, OwnerUserId = userId, IsPrimary = true });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<Branch> FindOrCreateBranchAsync(
        Guid businessId,
        Guid cityId,
        string name,
        string address,
        decimal latitude,
        decimal longitude,
        CancellationToken cancellationToken)
    {
        var branch = await db.Branches.SingleOrDefaultAsync(item => item.BusinessId == businessId && item.Name == name, cancellationToken);
        if (branch is not null)
        {
            return branch;
        }

        branch = new Branch
        {
            BusinessId = businessId,
            CityId = cityId,
            Name = name,
            Address = address,
            PostalCode = "0000000000",
            Latitude = latitude,
            Longitude = longitude,
            TimeZoneId = "Asia/Tehran",
            Status = BusinessStatus.Active
        };
        db.Branches.Add(branch);
        await db.SaveChangesAsync(cancellationToken);
        return branch;
    }
}
