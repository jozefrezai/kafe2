using System.Globalization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>UNARMED selected-branch recorded settlement read study. No route, service, SQL execution or payout.
/// Future caller must use exact manager session and one read-only-by-application serializable snapshot.</summary>
internal static class Ui13ManagerSettlementReadStudy
{
    internal static bool Accepted => false;
    internal const int Maximum=25;
    internal sealed record Filter(Guid Branch,DateOnly From,DateOnly Through,DateTimeOffset Start,DateTimeOffset End);
    internal sealed record Row(Guid InternalSettlementId,long AmountRial,SettlementState State,DateTimeOffset EligibleUtc,DateTimeOffset? SentUtc,
        DateTimeOffset? ConfirmedUtc,bool LinksValid);
    internal sealed record Item(string State,string AmountRial,DateTime EligibleUtc,DateTime? SentUtc,
        DateTime? ConfirmedUtc,string ElapsedEligibility,string Attention);
    internal sealed record Page(Guid BranchId,DateOnly From,DateOnly Through,DateTime AsOfUtc,
        string DateBasis,IReadOnlyList<Item> Items,bool HasMore);

    internal static Filter? CreateFilter(Guid branch,DateOnly from,DateOnly through)
    {
        if(branch==Guid.Empty||from.Year<1900||through.Year>9998||through<from||through.DayNumber-from.DayNumber>=31)return null;
        var start=Ui13ManagerReports.ToUtc(from);var end=Ui13ManagerReports.ToUtc(through.AddDays(1));
        return start.HasValue&&end.HasValue&&start<end?new(branch,from,through,start.Value,end.Value):null;
    }
    // Same exact finance intersection as existing summary, with an explicit single branch and both canonical scope predicates.
    // The existing finance scope relies on trusted DB scope constraints; this study excludes malformed dual-scope rows explicitly.
    private static IQueryable<Guid> Grant(KafeDbContext db,Guid actor,string permission)=>
        from branch in db.Branches.AsNoTracking()
        from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
        join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
        where actor!=Guid.Empty&&assignment.UserId==actor&&EF.Functions.Collate(grant.PermissionKey,"Latin1_General_100_BIN2")==permission&&
            EF.Functions.DataLength(grant.PermissionKey)==permission.Length*2&&
            ((assignment.BranchId==null&&assignment.CityId==null)||
             (assignment.BranchId==branch.Id&&assignment.CityId==null)||
             (assignment.BranchId==null&&assignment.CityId==branch.CityId))
        select branch.Id;
    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor,Guid branch)=>
        Grant(db,actor,"Reports.Branch").Intersect(Grant(db,actor,"Reports.Finance")).Where(x=>x==branch&&branch!=Guid.Empty);
    // Keep an inconsistent linked row in the bounded result as an invalid marker; never silently drop/pretend it is paid.
    // Trusted FK existence assumed, but Booking.Branch and Obligation.Purchase equality explicitly verified.
    internal static IQueryable<Row> Query(KafeDbContext db,Guid actor,Filter filter)=>
        (from request in db.Set<SettlementRequest>().AsNoTracking()
         join purchase in db.Set<Purchase>().AsNoTracking() on request.PurchaseId equals purchase.Id
         join booking in db.Bookings.AsNoTracking() on purchase.BookingId equals booking.Id
         join obligation in db.Set<LedgerDocument>().AsNoTracking() on request.ObligationDocumentId equals obligation.Id
         where Scope(db,actor,filter.Branch).Contains(purchase.BranchId)&&request.EligibleUtc>=filter.Start&&request.EligibleUtc<filter.End
         orderby request.EligibleUtc descending,request.Id descending
         select new Row(request.Id,request.AmountRial,request.State,request.EligibleUtc,request.SentUtc,request.ConfirmedUtc,
             purchase.BranchId==booking.BranchId&&obligation.PurchaseId==purchase.Id)).Take(Maximum+1);

    // Pure shaping; rejects malformed included rows including the truncation sentinel. No transfer or financial inference.
    internal static Page? Finish(Filter filter,IReadOnlyList<Row> rows,DateTimeOffset now)
    {
        if(CreateFilter(filter.Branch,filter.From,filter.Through)!=filter||now.Offset!=TimeSpan.Zero||rows.Count>Maximum+1)return null;
        var list=new List<Item>();var previous=DateTimeOffset.MaxValue;var seen=new HashSet<Guid>();
        foreach(var row in rows)
        {
            if(row.InternalSettlementId==Guid.Empty||!seen.Add(row.InternalSettlementId)||!row.LinksValid||row.AmountRial<=0||!Enum.IsDefined(row.State)||row.EligibleUtc==default||
                row.EligibleUtc<filter.Start||row.EligibleUtc>=filter.End||row.EligibleUtc>previous||
                (row.SentUtc is {} sent&&(sent<row.EligibleUtc||sent>now))||
                (row.ConfirmedUtc is {} confirmed&&(row.SentUtc is null||confirmed<row.SentUtc.Value||confirmed>now))||
                (row.State==SettlementState.Queued&&row.SentUtc.HasValue)||
                (row.State!=SettlementState.Queued&&!row.SentUtc.HasValue)||
                (row.State==SettlementState.Paid)!=row.ConfirmedUtc.HasValue)return null;
            previous=row.EligibleUtc;
            var endpoint=row.State==SettlementState.Paid?row.ConfirmedUtc!.Value:now;
            var age=endpoint-row.EligibleUtc;
            var elapsed=age<TimeSpan.Zero?"not-yet-eligible":age>=TimeSpan.FromHours(48)?"at-least-48h":
                age>=TimeSpan.FromHours(24)?"24-to-under-48h":"under-24h";
            var attention=row.State switch {
                SettlementState.Paid=>"recorded-paid",
                SettlementState.Unknown or SettlementState.Failed=>"review-recorded-state",
                _ when age>=TimeSpan.FromHours(48)=>"review-elapsed",
                _=>"none-recorded"
            };
            if(list.Count<Maximum)list.Add(new(row.State.ToString().ToLowerInvariant(),row.AmountRial.ToString(CultureInfo.InvariantCulture),
                row.EligibleUtc.UtcDateTime,row.SentUtc?.UtcDateTime,row.ConfirmedUtc?.UtcDateTime,elapsed,attention));
        }
        return new(filter.Branch,filter.From,filter.Through,now.UtcDateTime,"eligible",list,rows.Count>Maximum);
    }
}
