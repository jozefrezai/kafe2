using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record CustomerSupportRecord(Guid Id,string Subject,TicketState State,DateTimeOffset OpenedUtc);
public sealed class CustomerSupportReader(KafeDbContext db)
{
    internal static IQueryable<CustomerSupportRecord> Query(KafeDbContext db,Guid customer,int take,Guid[]? ids=null)
    {
        var scope=db.Set<SupportTicket>().AsNoTracking().Where(ticket=>ticket.OpenedById==customer);
        if(ids is not null)scope=scope.Where(ticket=>ids.Contains(ticket.Id));
        return scope.OrderByDescending(ticket=>ticket.OpenedUtc).ThenBy(ticket=>ticket.Id)
            .Select(ticket=>new CustomerSupportRecord(ticket.Id,ticket.Subject,ticket.State,ticket.OpenedUtc)).Take(take);
    }
    internal static bool MatchesCurrent(IReadOnlyList<CustomerSupportRecord> first,IReadOnlyList<CustomerSupportRecord> current)=>
        first.Count==current.Count&&first.ToHashSet().SetEquals(current);
    public async Task<IReadOnlyList<CustomerSupportRecord>?> ReadAsync(Guid customer,int take,CancellationToken ct)
    {
        if(customer==Guid.Empty||take is <1 or >26)return null;
        var first=await Query(db,customer,take).ToArrayAsync(ct);
        var ids=first.Select(x=>x.Id).ToArray();
        var current=ids.Length==0?[]:await Query(db,customer,take,ids).ToArrayAsync(ct);
        return MatchesCurrent(first,current)?first:null;
    }
}
