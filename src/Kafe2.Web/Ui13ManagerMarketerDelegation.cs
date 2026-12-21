using System.Data;
using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Changes only explicitly identified grants issued by this workflow.</summary>
internal static class Ui13ManagerMarketerDelegation
{
    internal const string Kind = "Ui13MarketerDelegation";
    internal const string GrantAction = "Ui13MarketerDelegationGranted";
    internal const string RevokeAction = "Ui13MarketerDelegationRevoked";

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Command(Guid RequestId, Guid BranchId, string? UserName,
        string? Permission, bool? Granted, bool? Confirm);

    internal static void Map(RouteGroupBuilder manager, string cookie)
        => manager.MapPost("/marketer-assignments/delegation",
            async (Command input, HttpContext http, KafeDbContext db, OrganizationSessions sessions,
                TimeProvider clock, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "private, no-store";
                if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
                if (!http.Request.Cookies.TryGetValue(cookie, out var token)) return Results.Unauthorized();
                if (!string.Equals(http.Request.Headers.Origin.ToString(), $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                    return Results.StatusCode(403);
                if (http.Request.Query.Count != 0 || input.RequestId == Guid.Empty || input.BranchId == Guid.Empty ||
                    input.Granted is not bool granted || input.Confirm is not true ||
                    input.UserName is not { Length: > 0 and <= 256 } userName || userName.Any(char.IsControl) ||
                    input.Permission is not ("Offers.Draft" or "Commission.Configure"))
                    return Results.BadRequest();

                var normalized = userName.Trim().Normalize().ToUpperInvariant();
                if (normalized.Length is 0 or > 256) return Results.BadRequest();
                var permission = input.Permission;
                try
                {
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                    if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } managerActor)
                        return Results.Unauthorized();
                    var access = new BranchAccessReader(db);
                    var allowed = access.ScopedBranchIds(managerActor.UserId, "Roles.AssignMarketer");
                    if (!await (from b in db.Branches
                                join business in db.Businesses on b.BusinessId equals business.Id
                                where b.Id == input.BranchId && business.Type == VenueType.Cafe &&
                                    allowed.Contains(b.Id)
                                select b.Id).AnyAsync(ct))
                        return Results.NotFound();

                    // Serialize commands for this target even when different managers are acting.
                    var target = await db.Database.SqlQuery<Guid>($"""
                        SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK)
                        WHERE NormalizedUserName={normalized} AND Id<>{managerActor.UserId}
                        """).SingleOrDefaultAsync(ct);
                    if (target == Guid.Empty || !await db.Users.AnyAsync(u => u.Id == target &&
                            EF.Functions.Collate(u.NormalizedUserName!, "Latin1_General_100_BIN2") == normalized &&
                            EF.Functions.DataLength(u.NormalizedUserName!) == normalized.Length * 2, ct) ||
                        (granted && (!await db.Users.AnyAsync(u => u.Id == target && u.TwoFactorEnabled &&
                            u.PasswordHash != null && u.PasswordHash != "", ct) ||
                            !await access.HasScopedPermissionAsync(target, input.BranchId, "Branch.RegisterMarketer", ct))))
                        return Results.NotFound();

                    var action = granted ? GrantAction : RevokeAction;
                    var prior = await db.Set<AuditRecord>().AsNoTracking()
                        .Where(a => a.ActorId == managerActor.UserId && a.CorrelationId == input.RequestId &&
                                    a.TargetKind == Kind).Take(2).ToArrayAsync(ct);
                    if (prior.Length != 0)
                    {
                        if (prior.Length != 1 || prior[0].TargetId != target || prior[0].BranchId != input.BranchId ||
                            prior[0].Action != action || prior[0].ReasonCode != permission) return Results.Conflict();
                        await tx.CommitAsync(ct);
                        return Results.Ok(new { replay = true });
                    }

                    // A distinct role for each account, branch and capability keeps independent grants untouched.
                    var tag = $"{Kind}.{target:N}.{input.BranchId:N}.{permission}";
                    var role = await db.Roles.SingleOrDefaultAsync(r => r.NormalizedName == tag.ToUpperInvariant(), ct);
                    if (role is null && !granted) return Results.NotFound();
                    if (role is null && granted)
                    {
                        if (!await db.Set<Permission>().AnyAsync(p => p.Key == permission, ct))
                            return Results.Conflict();
                        role = new IdentityRole<Guid> { Id = Guid.NewGuid(), Name = tag, NormalizedName = tag.ToUpperInvariant() };
                        db.Add(role);
                        db.Add(new RolePermission { RoleId = role.Id, PermissionKey = permission });
                        db.Add(NewAssignment(role.Id));
                    }
                    else if (role is not null)
                    {
                        var rolePermissions = await db.Set<RolePermission>().Where(p => p.RoleId == role.Id)
                            .Select(p => p.PermissionKey).Take(2).ToArrayAsync(ct);
                        var rows = await db.Set<ScopedRoleAssignment>().Where(a => a.RoleId == role.Id).Take(2).ToArrayAsync(ct);
                        if (role.Name != tag || role.NormalizedName != tag.ToUpperInvariant() ||
                            rolePermissions is not [var only] || only != permission ||
                            rows.Length > 1 || rows.Any(a => a.BranchId != input.BranchId || a.CityId != null || a.UserId != target) ||
                            await db.UserRoles.AnyAsync(r => r.RoleId == role.Id, ct))
                            return Results.Conflict();
                        if (rows.Length == 0 && granted) db.Add(NewAssignment(role.Id));
                        if (rows.Length == 1 && !granted) db.Remove(rows[0]);
                    }

                    db.Add(new AuditRecord
                    {
                        Id = Guid.NewGuid(), ActorId = managerActor.UserId, TargetId = target,
                        BranchId = input.BranchId, CorrelationId = input.RequestId, Action = action,
                        TargetKind = Kind, ReasonCode = permission, RecordedUtc = clock.GetUtcNow()
                    });
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { replay = false });

                    ScopedRoleAssignment NewAssignment(Guid roleId) => new()
                    { Id = Guid.NewGuid(), RoleId = roleId, BranchId = input.BranchId, UserId = target };
                }
                catch (SqlException error) when (error.Number is 1205 or 2601 or 2627)
                {
                    return Results.Conflict();
                }
                catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 1205 or 2601 or 2627 })
                {
                    return Results.Conflict();
                }
            });
}

