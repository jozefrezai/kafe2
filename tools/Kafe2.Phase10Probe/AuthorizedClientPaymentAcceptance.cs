using Kafe2.Application.Finance;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

internal static class AuthorizedClientPaymentAcceptance
{
    internal static async Task RecordTrustedSyntheticReceipt(string[] args)
    {
        if(args.Length!=3 || !Guid.TryParseExact(args[1],"D",out var payer) || payer==Guid.Empty ||
            !Guid.TryParseExact(args[2],"D",out var attempt) || attempt==Guid.Empty ||
            Environment.GetEnvironmentVariable("KAFE2_AUTHORIZED_CLIENT_ACCEPTANCE")!="1" ||
            Environment.GetEnvironmentVariable("KAFE2_AUTHORIZED_CLIENT_DATABASE") is not {} dbName ||
            dbName!=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB") ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable("KAFE2_AUTHORIZED_CLIENT_MARKER"),"D",out var marker) ||
            marker==Guid.Empty)
            throw new InvalidOperationException("The selected independent HTTPS acceptance fixture is required.");
        await using var v3=new KafeRestaurantWebDesignFactory().CreateDbContext([]);
        var factory=new CoreFactory(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(v3.Database.GetConnectionString()!).Options);
        await using var db=factory.CreateDbContext();
        var witness=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN COUNT(*)=1 AND SUM(CASE WHEN DeploymentId={marker} THEN 1 ELSE 0 END)=1 THEN 1 ELSE 0 END AS [Value]
            FROM dbo.AuthorizedClientAcceptanceMarker
            """).SingleAsync();
        if(witness!=1)throw new InvalidOperationException("The acceptance marker does not match.");
        var engine=new CheckoutSandboxFlow(factory,TimeProvider.System);
        var duplicate=await Task.WhenAll(engine.RespondAsync(payer,attempt,BankReplyKind.Received),
            engine.RespondAsync(payer,attempt,BankReplyKind.Received));
        if(duplicate.Any(x=>x.Outcome!=SandboxCheckoutOutcome.Reconciled))
            throw new InvalidOperationException("The sealed synthetic receipt was not reconciled for both requests.");
    }

    private sealed class CoreFactory(DbContextOptions<KafeDbContext> options):IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext()=>new(options);
    }
}
