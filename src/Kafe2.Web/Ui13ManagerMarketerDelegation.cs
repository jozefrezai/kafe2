using System.Data;
using System.Data.Common;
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
                if (!http.Request.Cookies.TryGetValue(cookie, out var token)||!OrganizationSessions.IsPortalBearer(token, OrganizationPortalRole.Manager)) return Results.Unauthorized();
                if (http.Request.Headers.Origin.Count != 1 || !string.Equals(http.Request.Headers.Origin[0], $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                    return Results.StatusCode(403);
                if (http.Request.Query.Count != 0 || input.RequestId == Guid.Empty || input.BranchId == Guid.Empty ||
                    input.Granted is not bool granted || input.Confirm is not true ||
                    input.UserName is not { Length: > 0 and <= 256 } userName || userName.Any(char.IsControl) ||
                    input.Permission is not ("Offers.Draft" or "Commission.Configure"))
                    return Results.BadRequest();

                string normalized;
                try { normalized = userName.Trim().Normalize().ToUpperInvariant(); }
                catch (ArgumentException) { return Results.BadRequest(); }
                if (normalized.Length is 0 or > 256) return Results.BadRequest();
                var permission = input.Permission;
                try
                {
                    if (!Ui13ManagerMarketerGrantPolicy.CanBegin(db)) return PortalAvailability.Unavailable();
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                    if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } managerActor ||
                        !Ui13ManagerMarketerGrantPolicy.Fresh(managerActor,clock))
                        return Results.Unauthorized();
                    if (!await Ui13ManagerMarketerGrantPolicy.CafeBranches(db,managerActor.UserId).AnyAsync(b=>b.Id==input.BranchId,ct))
                        return Results.NotFound();

                    // Serialize commands for this target even when different managers are acting.
                    var target = await db.Database.SqlQuery<Guid>($"""
                        SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK)
                        WHERE NormalizedUserName={normalized} AND Id<>{managerActor.UserId}
                        """).SingleOrDefaultAsync(ct);
                    if (target == Guid.Empty || !await db.Users.AnyAsync(u => u.Id == target &&
                            EF.Functions.Collate(u.NormalizedUserName!, "Latin1_General_100_BIN2") == normalized &&
                            EF.Functions.DataLength(u.NormalizedUserName!) == normalized.Length * 2, ct) ||
                        (granted && (!await Ui13ManagerMarketerGrantPolicy.CredentialReady(db,target).AnyAsync(ct) ||
                            !await Ui13ManagerMarketerGrantPolicy.MfaEnrollment(db,target).AnyAsync(ct) ||
                            !await Ui13ManagerMarketerGrantPolicy.Scope(db,target,Ui13ManagerMarketerGrantPolicy.Register).AnyAsync(id=>id==input.BranchId,ct))))
                        return Results.NotFound();

                    var action = granted ? GrantAction : RevokeAction;
                    // Intentionally also pick DB-collation aliases: an alias workflow record is a conflict,
                    // not an authorized replay or grounds to issue a fresh mutation. ExactReplay rechecks bytes.
                    var prior = await db.Set<AuditRecord>().AsNoTracking()
                        .Where(a => a.ActorId == managerActor.UserId && a.CorrelationId == input.RequestId &&
                                    a.TargetKind == Kind).Take(2).ToArrayAsync(ct);
                    if (prior.Length != 0)
                    {
                        if (!Ui13ManagerMarketerGrantPolicy.ExactReplay(prior,managerActor.UserId,input.RequestId,target,input.BranchId,action,permission))
                            return Results.Conflict();
                        if (!Ui13ManagerMarketerGrantPolicy.SameFresh(managerActor,await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct),clock))
                            return Results.Unauthorized();
                        await tx.RollbackAsync(ct); // replay is read only
                        if (!Ui13ManagerMarketerGrantPolicy.Fresh(managerActor,clock)) return Results.Unauthorized();
                        return Results.Ok(new { replay = true });
                    }

                    // Require canonical master permission on every new grant mutation, including a dormant
                    // dedicated role assignment. Revocation must remain possible for an ineligible account.
                    if (granted && !await Ui13ManagerMarketerGrantPolicy.MasterPermission(db,permission).AnyAsync(ct))
                        return Results.Conflict();
                    // A distinct role for each account, branch and capability keeps independent grants untouched.
                    var tag = $"{Kind}.{target:N}.{input.BranchId:N}.{permission}";
                    var role = await db.Roles.SingleOrDefaultAsync(r => r.NormalizedName == tag.ToUpperInvariant(), ct);
                    if (role is null && !granted) return Results.NotFound();
                    if (role is null && granted)
                    {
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
                        if (!Ui13ManagerMarketerGrantPolicy.DedicatedRoleShape(role,tag,permission,rolePermissions,rows,target,input.BranchId,
                                await db.UserRoles.AnyAsync(r=>r.RoleId==role.Id,ct)))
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
                    if (!Ui13ManagerMarketerGrantPolicy.Fresh(managerActor,clock)) return Results.Unauthorized();
                    await db.SaveChangesAsync(ct);
                    if (!Ui13ManagerMarketerGrantPolicy.SameFresh(managerActor,await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct),clock))
                        return Results.Unauthorized();
                    // The last authorization deadline is checked before COMMIT while serializable locks are held.
                    // Once commit succeeds, do not misreport a committed operation as unauthorized.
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
                catch (DbException) { return PortalAvailability.Unavailable(); }
                catch (DbUpdateException) { return PortalAvailability.Unavailable(); }
                catch (InvalidOperationException) { return PortalAvailability.Unavailable(); }
            });
}

