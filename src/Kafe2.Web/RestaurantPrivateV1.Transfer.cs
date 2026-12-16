using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    // Per-process synthetic key, purpose-separated from the PIN/QR and session keys.
    public sealed class PreviewTransferKey
    {
        internal byte[] Secret { get; }=RandomNumberGenerator.GetBytes(32);
    }

    private static void MapTransferPreview(RouteGroupBuilder routes, Func<HttpContext, Guid> customer)
    {
        routes.MapPost("/reservations/{reservationId}/transfers",async (string reservationId,HttpContext http,
            KafeDbContext db,TimeProvider clock,VisitCredentialHasher admission,PreviewTransferKey key,CancellationToken ct)=>
        {
            if(!Guid.TryParseExact(reservationId,"D",out var id)||id==Guid.Empty||!IdempotencyKey(http.Request,out _))
                return Error(400,"invalid_request");
            var body=await ReadFields(http.Request,ct);
            if(body?.Count!=1 || !body.TryGetValue("recipientPhone",out var phone)||phone.ValueKind!=JsonValueKind.String)
                return Error(400,"invalid_request");
            // No SMS is dispatched. A real telephone number is never accepted by this synthetic route.
            if(phone.GetString() is not {Length:13} number || !number.StartsWith("+989000000",StringComparison.Ordinal) ||
                !number.AsSpan(10).ToArray().All(char.IsAsciiDigit))
                return Error(400,"invalid_request");
            var result=await new BookingTransferWriter(db,clock,admission,key.Secret)
                .RequestAsync(customer(http),id,number,ct);
            return result.Outcome switch
            {
                TransferOutcome.Requested or TransferOutcome.Replayed => Results.Ok(new{transferId=result.TransferId,state="pending"}),
                TransferOutcome.Forbidden or TransferOutcome.Missing => Error(404,"not_found"),
                TransferOutcome.WindowClosed => Error(409,"transfer_window_closed"),
                TransferOutcome.ConflictingPendingRequest => Error(409,"transfer_already_pending"),
                _ => Error(400,"invalid_request")
            };
        });

        routes.MapPost("/reservation-transfers/{transferId}/accept",async (string transferId,HttpContext http,
            KafeDbContext db,TimeProvider clock,VisitCredentialHasher admission,PreviewTransferKey key,PreviewVisitCodeDeriver derivation,CancellationToken ct)=>
        {
            if(!Guid.TryParseExact(transferId,"D",out var id)||id==Guid.Empty||!IdempotencyKey(http.Request,out _)||
                (await ReadFields(http.Request,ct))?.Count!=0)
                return Error(400,"invalid_request");
            var result=await new BookingTransferWriter(db,clock,admission,key.Secret,derivation).AcceptAsync(customer(http),id,ct);
            return result.Outcome switch
            {
                TransferOutcome.Accepted => Results.Ok(new{transferId=id,state="accepted",pin=result.ShortCode,qr=result.QrCode}),
                TransferOutcome.Replayed => Results.Ok(new{transferId=id,state="accepted"}),
                TransferOutcome.Forbidden or TransferOutcome.Missing => Error(404,"not_found"),
                TransferOutcome.WindowClosed => Error(409,"transfer_window_closed"),
                _ => Error(400,"invalid_request")
            };
        });
    }
}
