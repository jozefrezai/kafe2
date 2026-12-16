using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    // Private local preview only; not part of the stable public catalog.
    private static void MapInvoicePreview(RouteGroupBuilder routes, Func<HttpContext, Guid> customer)
    {
        routes.MapGet("/orders/{orderId}/invoice", async (string orderId, HttpContext http,
            KafeDbContext db, CancellationToken ct) =>
        {
            if (!Guid.TryParseExact(orderId, "D", out var id) || id == Guid.Empty)
                return Error(400, "invalid_request");

            // Follow the order API's payer ownership boundary; booking transfers do not transfer payment records.
            var payer = customer(http);
            var invoice = await (from purchase in db.Set<Purchase>().AsNoTracking()
                                 join saved in db.Set<PurchaseInvoice>().AsNoTracking() on purchase.Id equals saved.PurchaseId
                                 where purchase.Id == id && purchase.PayerId == payer
                                 orderby saved.Revision descending
                                 select new { invoiceId = saved.Id, orderId = purchase.Id, saved.Revision,
                                     saved.NominalRial, saved.State, saved.IssuedUtc, saved.AutoAcceptAtUtc,
                                     saved.FinalizedAtUtc }).FirstOrDefaultAsync(ct);
            if (invoice is null) return Error(404, "not_found");
            return Results.Ok(new { invoice.invoiceId, invoice.orderId, invoice.Revision, invoice.NominalRial,
                state = invoice.State.ToString().ToLowerInvariant(), invoice.IssuedUtc, invoice.AutoAcceptAtUtc,
                invoice.FinalizedAtUtc });
        });
    }
}
