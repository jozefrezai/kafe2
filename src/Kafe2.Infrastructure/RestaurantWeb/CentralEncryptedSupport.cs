using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum CentralTicketStatus { Recorded, Replay, NotFound, Conflict, Unavailable }
public sealed record CentralTicket(Guid Id,string Subject,string Status,DateTime CreatedAt);
public sealed record CentralTicketPage(IReadOnlyList<CentralTicket> Items,string? NextCursor);

public sealed class CentralEncryptedSupport(KafeDbContext core,KafeRestaurantWebDbContext v3,
    IDataProtectionProvider protector,TimeProvider time)
{
    private sealed record Info(Guid Id,string Subject,DateTimeOffset OpenedUtc,DateTimeOffset? ClosedUtc);
    private sealed record Memo(byte[] ProtectedBody);
    private static CentralTicket Public(Info i)=>new(i.Id,i.Subject,i.ClosedUtc.HasValue?"closed":"open",i.OpenedUtc.UtcDateTime);
    private IDataProtector For(Guid ticket)=>protector.CreateProtector("Kafe2.Growth.Support.v1",ticket.ToString("N"));
    private async Task<bool> IsEnabled(CancellationToken ct)
    {
        SyntheticModelBudget.RequireFixture(v3);
        if(core.Database.GetConnectionString()!=v3.Database.GetConnectionString())return false;
        return await core.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM v2.FeatureActivations WHERE Feature={(int)GrowthFeature.SupportChat} AND Enabled=1
            """).AnyAsync(ct);
    }
    private static Guid Derive(Guid actor,Guid scope,Guid request,string label) =>
        new(SHA256.HashData(Encoding.ASCII.GetBytes($"{label}:{actor:N}:{scope:N}:{request:N}")).AsSpan(0,16));

    public async Task<CentralTicketPage?> ListAsync(Guid actor,int limit,string? cursor,CancellationToken ct)
    {
        if(!await IsEnabled(ct))return null;
        Guid? id=null;
        if(cursor is not null)
        {
            if(!Guid.TryParseExact(cursor,"N",out var parsed)||parsed==Guid.Empty)return null;
            id=parsed;
        }
        var anchor=id is Guid mark?await core.Database.SqlQuery<Info>($"""
            SELECT Id,Subject,OpenedUtc,ClosedUtc FROM v2.GrowthSupportThreads WHERE Id={mark} AND CustomerId={actor}
            """).SingleOrDefaultAsync(ct):null;
        if(id.HasValue&&anchor is null)return null;
        var rows=await core.Database.SqlQuery<Info>($"""
            SELECT TOP({limit+1}) Id,Subject,OpenedUtc,ClosedUtc
            FROM v2.GrowthSupportThreads WHERE CustomerId={actor}
              AND ({id} IS NULL OR OpenedUtc<{anchor?.OpenedUtc} OR (OpenedUtc={anchor?.OpenedUtc} AND Id<{id}))
            ORDER BY OpenedUtc DESC,Id DESC
            """).ToListAsync(ct);
        return new(rows.Take(limit).Select(Public).ToArray(),rows.Count>limit?rows[limit-1].Id.ToString("N"):null);
    }

    public async Task<(CentralTicketStatus Status,CentralTicket? Ticket)> OpenAsync(Guid actor,Guid key,string subject,
        string message,Guid? order,CancellationToken ct)
    {
        if(!await IsEnabled(ct))return (CentralTicketStatus.Unavailable,null);
        var thread=Derive(actor,Guid.Empty,key,"ticket");var first=Derive(actor,thread,key,"first");
        await using var tx=await core.Database.BeginTransactionAsync(ct);
        if(!await BookingAllocation.Lock(core,"AspNetUsers",actor,ct))return (CentralTicketStatus.NotFound,null);
        if(order is Guid purchase && !await core.Set<Kafe2.Domain.Trading.Purchase>().AnyAsync(x=>x.Id==purchase&&x.PayerId==actor,ct))
            return (CentralTicketStatus.NotFound,null);
        var prior=await Thread(actor,thread,ct);
        if(prior is not null)
        {
            var linked=(await core.Database.SqlQuery<Guid>($"""
                SELECT PurchaseId AS [Value] FROM v3.CentralTicketOrders WHERE ThreadId={thread}
                """).ToListAsync(ct)).SingleOrDefault();
            var old=await Message(actor,thread,first,ct);
            return (linked==(order??Guid.Empty)&&prior.Subject==subject&&Same(thread,old,message))
                ?(CentralTicketStatus.Replay,Public(prior)):(CentralTicketStatus.Conflict,null);
        }
        var now=time.GetUtcNow().ToUniversalTime();
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.GrowthSupportThreads(Id,CustomerId,Subject,OpenedUtc) VALUES({thread},{actor},{subject},{now});
            """,ct);
        if(order is Guid o)await core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.CentralTicketOrders(ThreadId,PurchaseId) VALUES({thread},{o});
            """,ct);
        await InsertMessage(actor,thread,first,message,now,ct);
        await tx.CommitAsync(ct);
        return (CentralTicketStatus.Recorded,new(thread,subject,"open",now.UtcDateTime));
    }

    public async Task<CentralTicketStatus> AppendAsync(Guid actor,Guid thread,Guid key,string message,CancellationToken ct)
    {
        if(!await IsEnabled(ct))return CentralTicketStatus.Unavailable;
        await using var tx=await core.Database.BeginTransactionAsync(ct);
        if(!await BookingAllocation.Lock(core,"AspNetUsers",actor,ct))return CentralTicketStatus.NotFound;
        var ticket=await Thread(actor,thread,ct);
        if(ticket is null)return CentralTicketStatus.NotFound;
        var id=Derive(actor,thread,key,"reply");
        var prior=await Message(actor,thread,id,ct);
        if(prior is not null)return Same(thread,prior,message)?CentralTicketStatus.Replay:CentralTicketStatus.Conflict;
        if(ticket.ClosedUtc.HasValue)return CentralTicketStatus.Conflict;
        await InsertMessage(actor,thread,id,message,time.GetUtcNow().ToUniversalTime(),ct);
        await tx.CommitAsync(ct);
        return CentralTicketStatus.Recorded;
    }

    private Task<Info?> Thread(Guid actor,Guid id,CancellationToken ct)=>core.Database.SqlQuery<Info>($"""
        SELECT Id,Subject,OpenedUtc,ClosedUtc FROM v2.GrowthSupportThreads WITH(UPDLOCK,HOLDLOCK)
        WHERE CustomerId={actor} AND Id={id}
        """).SingleOrDefaultAsync(ct);
    private Task<Memo?> Message(Guid actor,Guid ticket,Guid id,CancellationToken ct)=>core.Database.SqlQuery<Memo>($"""
        SELECT ProtectedBody FROM v2.GrowthSupportMessages WHERE AuthorId={actor} AND ThreadId={ticket} AND Id={id}
        """).SingleOrDefaultAsync(ct);
    private bool Same(Guid ticket,Memo? encoded,string expected)
    {
        if(encoded is null)return false;
        try{return string.Equals(Encoding.UTF8.GetString(For(ticket).Unprotect(encoded.ProtectedBody)),expected,StringComparison.Ordinal);}
        catch(CryptographicException){return false;}
    }
    private Task<int> InsertMessage(Guid actor,Guid ticket,Guid id,string body,DateTimeOffset now,CancellationToken ct)
    {
        var encrypted=For(ticket).Protect(Encoding.UTF8.GetBytes(body));
        return core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.GrowthSupportMessages(Id,ThreadId,AuthorId,ProtectedBody,CreatedUtc) VALUES({id},{ticket},{actor},{encrypted},{now});
            """,ct);
    }
}