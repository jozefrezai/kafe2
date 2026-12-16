using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record SandboxSweepResult(RescheduleExpiryRun CheckoutExpiry, RescheduleExpiryRun MoveExpiry,
    NoShowJobOutcome VisitDeadline, InvoiceJobOutcome Invoice, SettlementJobOutcome Settlement, NoticePumpOutcome Notice, InitialReceiptPumpOutcome GatewayReceipt);

/// <summary>One bounded sweep of durable LocalDB jobs. Does not use any external provider.</summary>
public sealed class SandboxScheduledJobSweep(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    private readonly SandboxFactory isolated = new(factory);
    private InitialGatewayReceiptPump? receipts;

    public async Task<SandboxSweepResult> RunOnceAsync(CancellationToken ct = default)
    {
        receipts ??= new InitialGatewayReceiptPump(isolated, clock);
        var expiry = new RescheduleExpiryWorker(isolated, clock);
        var bank = await receipts.RunOneAsync(ct: ct);
        return new(await expiry.RunCheckoutOneAsync(ct: ct), await expiry.RunOneAsync(ct),
            await new NoShowJobWorker(isolated, clock).RunOneAsync(ct: ct),
            await new InvoiceJobWorker(isolated, clock).RunOneAsync(ct),
            await new SimulatedSettlementJobWorker(isolated, clock).RunOneAsync(ct: ct),
            await new OperationalNoticePump(isolated, clock).RunOneAsync(ct: ct), bank);
    }

    private sealed class SandboxFactory(IDbContextFactory<KafeDbContext> factory) : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext()
        {
            var db = factory.CreateDbContext();
            if (CheckoutSandboxFlow.IsSandbox(db)) return db;
            db.Dispose();
            throw new InvalidOperationException("The scheduler sweep is limited to an isolated Kafe2 LocalDB test or demo.");
        }
    }
}
