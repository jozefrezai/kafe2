using Kafe2.Domain.Trading;
using Kafe2.Application.Finance;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record CustomerInitialPurchase(Guid Id,DateTimeOffset PurchasedUtc,PurchaseKind Kind,long NominalRial,long PayableRial,
    int DiscountBasisPoints,PaymentState State,bool InitialProof);
public sealed class CustomerInitialPurchasesReader(KafeDbContext db)
{
    internal sealed record Candidate(Guid Id,Guid BookingId,Guid BranchId,Guid PayerId,DateTimeOffset PurchasedUtc,PurchaseKind Kind,
        long Nominal,long Payable,int Discount,Guid PaymentId,Guid Requester,long PaymentNominal,long Total,long Wallet,long Gateway,int PaymentDiscount,PaymentState State);
    internal static IQueryable<Candidate> Query(KafeDbContext db,Guid payer,Guid[]? ids=null)
    {
        var purchases=db.Set<Purchase>().AsNoTracking();
        if(ids is not null)purchases=purchases.Where(x=>ids.Contains(x.Id));
        return from order in purchases
               join booking in db.Bookings.AsNoTracking() on new{order.BranchId,Id=order.BookingId} equals new{booking.BranchId,booking.Id}
               join payment in db.Set<PurchasePayment>().AsNoTracking() on order.Id equals payment.PurchaseId
               where order.PayerId==payer&&payment.RequestedById==payer&&!payment.IsOnsiteIncrease
               orderby order.PurchasedUtc descending,order.Id descending
               select new Candidate(order.Id,booking.Id,order.BranchId,order.PayerId,order.PurchasedUtc,order.Kind,
                   order.NominalRial,order.PayableRial,order.DiscountBasisPoints,payment.Id,payment.RequestedById,payment.NominalRial,payment.TotalRial,
                   payment.WalletRial,payment.GatewayRial,payment.DiscountBasisPoints,payment.State);
    }
    internal static bool Valid(Candidate r,Guid payer)=>
        payer!=Guid.Empty&&r.PayerId==payer&&r.Requester==payer&&r.Id!=Guid.Empty&&r.BookingId!=Guid.Empty&&r.BranchId!=Guid.Empty&&r.PaymentId!=Guid.Empty&&
        r.PurchasedUtc!=default&&r.Kind is (PurchaseKind.PrepaidCredit or PurchaseKind.Preorder)&&Enum.IsDefined(r.State)&&
        r.Nominal>0&&r.Payable>=0&&r.Payable<=r.Nominal&&r.Discount is >=0 and <=10000&&r.PaymentNominal==r.Nominal&&r.Total==r.Payable&&r.PaymentDiscount==r.Discount&&PriceAndRefundPolicy.ApplyDiscount(r.Nominal,r.Discount)==r.Payable&&
        r.Wallet>=0&&r.Gateway>=0&&(decimal)r.Wallet+r.Gateway==r.Total;
    internal static (Purchase,PurchasePayment) Evidence(Candidate r)=>
        (new Purchase{Id=r.Id,BookingId=r.BookingId,BranchId=r.BranchId,PayerId=r.PayerId,NominalRial=r.Nominal,PayableRial=r.Payable,DiscountBasisPoints=r.Discount},
        new PurchasePayment{Id=r.PaymentId,PurchaseId=r.Id,RequestedById=r.Requester,NominalRial=r.PaymentNominal,TotalRial=r.Total,WalletRial=r.Wallet,GatewayRial=r.Gateway,DiscountBasisPoints=r.PaymentDiscount,State=r.State,IsOnsiteIncrease=false});
    internal static async Task<IReadOnlyList<CustomerInitialPurchase>?> FinishAsync(Guid payer,IReadOnlyList<Candidate> first,
        int take,Func<Candidate,CancellationToken,Task<bool>> proof,CancellationToken ct)
    {
        if(take is <1 or >26||first.Count>take||first.Any(r=>!Valid(r,payer))||
            first.Select(x=>x.Id).Distinct().Count()!=first.Count)return null;
        var result=new List<CustomerInitialPurchase>();
        foreach(var row in first)
        {
            var verified=row.State==PaymentState.Received&&await proof(row,ct);
            result.Add(new(row.Id,row.PurchasedUtc,row.Kind,row.Nominal,row.Payable,row.Discount,row.State,verified));
        }
        return result;
    }
    internal static bool MatchesCurrent(IReadOnlyList<Candidate> first,IReadOnlyList<Candidate> current)=>
        first.Count==current.Count&&first.ToHashSet().SetEquals(current);
    public async Task<IReadOnlyList<CustomerInitialPurchase>?> ReadAsync(Guid payer,int take,CancellationToken ct)
    {
        if(payer==Guid.Empty||take is <1 or >26)return null;
        var first=await Query(db,payer).Take(take).ToArrayAsync(ct);
        var ids=first.Select(x=>x.Id).ToArray();
        // Initial proof uses only the existing financial journal or separate exact zero-due proof, never a gateway action.
        async Task<bool> Proof(Candidate row,CancellationToken stop){var (order,payment)=Evidence(row);return await InitialCheckoutEvidence.IsConfirmedAsync(db,order,payment,stop);}
        var projected=await FinishAsync(payer,first,take,Proof,ct);
        if(projected is null)return null;
        // Final narrow current scope/state re-observation after all evidence reads. Point-in-time, no atomic post-read guarantee.
        var current=ids.Length==0?[]:await Query(db,payer,ids).Take(take).ToArrayAsync(ct);
        return MatchesCurrent(first,current)?projected:null;
    }
}
