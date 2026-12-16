using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GatewayReceiptLocalDbTests
{
    [LocalDbFact]
    public async Task BadInquiryCannotPostAndDuplicateVerifiedCreditCreatesOneEventAfterDefinitiveDecline()
    {
        await using var seed = Phase02SqlFixture.Context();
        var bundle = await Phase02SqlFixture.AddOrderAsync(seed);
        var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = bundle.Purchase, RequestedById = bundle.Customer,
            RequestKey = Guid.NewGuid(), NominalRial = 100_000, DiscountBasisPoints = 1000, TotalRial = 90_000, GatewayRial = 90_000,
            State = PaymentState.Verifying };
        var attempt = new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = payment.Id, ProviderCode = "fixture-bank",
            RequestReference = Guid.NewGuid().ToString("N"), StartedUtc = Phase02SqlFixture.Noon, State = PaymentState.Verifying };
        seed.AddRange(payment, attempt);
        await seed.SaveChangesAsync();
        var config = new TrustedGatewayConfiguration(attempt.ProviderCode, "fixture-merchant", GatewayMoneyUnit.Toman);
        var now = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon.AddMinutes(5));
        var correct = new VerifiedBankReply(attempt.ProviderCode, attempt.RequestReference, config.MerchantPublicId,
            BankReplyKind.Received, new(9000, GatewayMoneyUnit.Toman), Guid.NewGuid().ToString("N"));

        await using var wrong = Phase02SqlFixture.Context();
        Assert.Equal(ReceiptWriteOutcome.NeedsReview, await new GatewayReceiptWriter(wrong, now)
            .ApplyInquiryAsync(attempt.Id, config, correct with { Amount = new(9001, GatewayMoneyUnit.Toman) }));
        await using var declined = Phase02SqlFixture.Context();
        Assert.Equal(ReceiptWriteOutcome.DefinitivelyDeclined, await new GatewayReceiptWriter(declined, now)
            .ApplyInquiryAsync(attempt.Id, config, correct with { Kind = BankReplyKind.Declined }));
        await using var first = Phase02SqlFixture.Context();
        await using var second = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new GatewayReceiptWriter(first, now).ApplyInquiryAsync(attempt.Id, config, correct),
            new GatewayReceiptWriter(second, now).ApplyInquiryAsync(attempt.Id, config, correct));
        Assert.Single(results, x => x == ReceiptWriteOutcome.ReceiptedOnce);
        Assert.Single(results, x => x == ReceiptWriteOutcome.Replayed);
        await using var verified = Phase02SqlFixture.Context();
        var receipt = await verified.Set<GatewayAttempt>().SingleAsync(a => a.Id == attempt.Id);
        Assert.Equal(PaymentState.Received, receipt.State);
        Assert.Equal(correct.ProviderReference, receipt.ProviderReference);
        Assert.Equal(now.GetUtcNow(), receipt.FundsReceivedUtc);
        Assert.Equal(PaymentState.Verifying, (await verified.Set<PurchasePayment>().SingleAsync(p => p.Id == payment.Id)).State);
        Assert.Equal(1, await verified.Set<OutboxEvent>().CountAsync(x => x.EventKey == $"gateway-funds-observed:{attempt.Id:N}"));
    }
}
