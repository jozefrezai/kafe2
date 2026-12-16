using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal static class QueuePolicyProbe
{
    internal static async Task Run(KafeRestaurantWebDbContext v3,DbContextOptions<KafeDbContext> opts,
        Guid branch,Guid seat,Guid cafe,TimeProvider clock)
    {
        await using var core=new KafeDbContext(opts);
        var now=clock.GetUtcNow();
        var actors=Enumerable.Range(0,5).Select(_ => Guid.NewGuid()).ToArray();
        var manager=actors[0]; var scoped=actors[1];
        core.Users.AddRange(actors.Select(id => new KafeUser {Id=id,UserName="queue-test-"+id.ToString("N"),
            TwoFactorEnabled=id==manager || id==scoped}));
        await core.SaveChangesAsync();
        var role=Guid.NewGuid();
        core.Add(new IdentityRole<Guid> { Id=role,Name="Synthetic Queue Manager" });
        core.Add(new RolePermission{RoleId=role,PermissionKey=RestaurantQueuePolicyWriter.Permission});
        core.Add(new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=manager,RoleId=role});
        core.Add(new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=scoped,RoleId=role,BranchId=branch});
        await core.SaveChangesAsync();

        var writer=new RestaurantQueuePolicyWriter(v3,clock);
        var existing=(await core.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v3.RestaurantWaitEntries WHERE BranchId={branch} AND IsOpen=1
                AND (State=2 OR WindowEndUtc>{now})
            """).ToListAsync()).Single();
        var policy=new RestaurantQueuePolicy(0,existing+2,14,60,2);
        // Keep this test isolated from the earlier invitation to a different table, which is intentionally still active.
        seat=Guid.NewGuid();
        core.SeatResources.Add(new SeatResource{Id=seat,BranchId=branch,Label="Queue policy probe",Seats=4,
            OnlineSeats=4,DefaultVisitMinutes=60,CleanupMinutes=15,MinimumKind=MinimumKind.None});
        await core.SaveChangesAsync();
        var who=new OrganizationSessionPrincipal(manager,now.AddHours(1));
        var key=Guid.NewGuid();
        Check(await writer.RecordAsync(null,branch,key,policy)==QueuePolicyChange.NotAllowed &&
            await writer.RecordAsync(new(scoped,now.AddHours(1)),branch,key,policy)==QueuePolicyChange.NotAllowed &&
            await writer.RecordAsync(who with { ExpiresUtc=now },branch,key,policy)==QueuePolicyChange.NotAllowed,
            "queue settings need a current organization principal and dedicated global permission");
        Check(await writer.RecordAsync(who,cafe,key,policy)==QueuePolicyChange.NotRestaurant &&
            await writer.RecordAsync(who,branch,key,policy with { InvitationMinutes=0 })==QueuePolicyChange.Invalid,
            "queue policy rejects cafes and values outside the supported limits");
        Check(await writer.RecordAsync(who,branch,key,policy)==QueuePolicyChange.Recorded &&
            await writer.RecordAsync(who,branch,key,policy)==QueuePolicyChange.Replayed &&
            await writer.RecordAsync(who,branch,key,policy with {InvitationMinutes=6})==QueuePolicyChange.Conflict &&
            await writer.RecordAsync(who,branch,Guid.NewGuid(),policy)==QueuePolicyChange.Conflict,
            "manager policy versions are replayable and stale changes are rejected");

        var start=new DateTimeOffset(2026,12,22,10,0,0,TimeSpan.Zero);
        var adm=new RestaurantWaitRegistrationWriter(v3,clock);
        var first=new WaitRegistration(Guid.NewGuid(),start,start.AddMinutes(40),2);
        Check(await adm.JoinAsync(actors[2],branch,first with {ToUtc=start.AddMinutes(61)})==WaitRegistrationStatus.Invalid &&
            await adm.JoinAsync(actors[2],branch,first)==WaitRegistrationStatus.Joined &&
            await adm.JoinAsync(actors[3],branch,first with{RequestKey=Guid.NewGuid()})==WaitRegistrationStatus.Joined &&
            await adm.JoinAsync(actors[4],branch,first with{RequestKey=Guid.NewGuid()})==WaitRegistrationStatus.Full,
            "new admissions enforce manager-saved queue length and maximum time window");
        await using var available=new KafeDbContext(opts);
        var offer=await new RestaurantWaitInvitationWriter(available,clock).TryOfferAsync(branch,seat,start);
        Check(offer.Result==WaitInvitationResult.Offered &&
            (await new RestaurantWaitInvitationInbox(v3,clock).ReadAvailableAsync(actors[2])).Single().ExpiresUtc==now.AddMinutes(2),
            "dispatch uses branch policy and creates a real two-minute hold");
        Check(await writer.RecordAsync(who,branch,Guid.NewGuid(),policy with { Revision=1,InvitationMinutes=3 })==QueuePolicyChange.Recorded &&
            (await new RestaurantWaitInvitationInbox(v3,clock).ReadAvailableAsync(actors[2])).Single().ExpiresUtc==now.AddMinutes(2),
            "a new policy does not move the deadline on an existing invitation");

        var runAt=now.AddMinutes(2);
        var advanced=new FakeClock(runAt);
        using var worker=new RestaurantWaitQueueWorker(new ProbeCoreFactory(opts),advanced,TimeSpan.FromMilliseconds(50));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        var next=new RestaurantWaitInvitationInbox(v3,advanced);
        try
        {
            while((await next.ReadAvailableAsync(actors[3],timeout.Token)).Count==0)
                await Task.Delay(50,timeout.Token);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
        var result=(await next.ReadAvailableAsync(actors[3])).Single();
        Check(result.ExpiresUtc==runAt.AddMinutes(3) && result.StartsUtc==start &&
            (await next.ReadAvailableAsync(actors[2])).Count==0,
            "hosted worker transfers expired hold to the next customer using the latest manager policy without changing system time");

        var before = await core.Bookings.CountAsync();
        await v3.GetService<IMigrator>().MigrateAsync("20261215094400_SandboxModelBudgetReservations");
        var absent=(await v3.Database.SqlQuery<int>($"""
            SELECT CASE WHEN OBJECT_ID(N'v3.RestaurantQueuePolicies') IS NULL AND NOT EXISTS
                (SELECT 1 FROM dbo.Permissions WHERE [Key]={RestaurantQueuePolicyWriter.Permission})
                THEN 1 ELSE 0 END AS [Value]
            """).ToListAsync()).Single();
        await v3.Database.MigrateAsync();
        Check(absent==1 && await core.Bookings.CountAsync()==before &&
            (await next.ReadAvailableAsync(actors[3])).Single().InvitationId==result.InvitationId,
            "policy-only rollback and upgrade preserve old bookings and active invitations");
    }
    private static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }
}
