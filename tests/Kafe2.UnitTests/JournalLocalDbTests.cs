using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class JournalLocalDbTests
{
    private static KafeDbContext NewContext()
    {
        var name = Environment.GetEnvironmentVariable("KAFE2_TEST_DATABASE");
        if (name is null || !System.Text.RegularExpressions.Regex.IsMatch(name, "^Kafe2_Test_Phase01_[a-f0-9]{12}$"))
            throw new InvalidOperationException("Only a dedicated test database is allowed.");
        var cs = new SqlConnectionStringBuilder
        {
            DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = name, IntegratedSecurity = true, ConnectTimeout = 10
        };
        return new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs.ConnectionString).Options);
    }

    [LocalDbFact]
    public async Task BalancedAtomicReplayAndAppendOnlyHistory()
    {
        var at = new DateTimeOffset(2026, 12, 14, 6, 0, 0, TimeSpan.Zero);
        await using var seed = NewContext();
        var user = new KafeUser { Id = Guid.NewGuid(), UserName = "synthetic-journal-user" };
        var source = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.GatewayClearing };
        var target = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = user.Id };
        seed.AddRange(user, source, target);
        await seed.SaveChangesAsync();

        var key = "test:journal:" + Guid.NewGuid().ToString("N");
        var valid = new PostJournal(key, null, null, at, [new(source.Id, EntrySide.Debit, 500), new(target.Id, EntrySide.Credit, 500)]);
        await using var first = NewContext();
        await using var second = NewContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new JournalWriter(first).PostAsync(valid with
        {
            Lines = [new(source.Id, EntrySide.Debit, 499), new(target.Id, EntrySide.Credit, 500)]
        }));
        Assert.False(await seed.Set<LedgerDocument>().AnyAsync(x => x.EventKey == key));

        var outcomes = await Task.WhenAll(new JournalWriter(first).PostAsync(valid), new JournalWriter(second).PostAsync(valid));
        var posted = Assert.Single(outcomes, x => !x.Replayed);
        Assert.Equal(posted.DocumentId, Assert.Single(outcomes, x => x.Replayed).DocumentId);
        Assert.Equal(2, await seed.Set<LedgerEntry>().CountAsync(x => x.DocumentId == posted.DocumentId));

        await using var rejected = NewContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new JournalWriter(rejected).PostAsync(valid with
        {
            Lines = [new(source.Id, EntrySide.Debit, 450), new(target.Id, EntrySide.Credit, 450)]
        }));

        await using var correct = NewContext();
        var adjustment = await new JournalWriter(correct).PostAsync(new PostJournal(
            key + ":adjust", null, posted.DocumentId, at,
            [new(target.Id, EntrySide.Debit, 100), new(source.Id, EntrySide.Credit, 100)]));
        Assert.Equal(posted.DocumentId, await seed.Set<LedgerDocument>().Where(x => x.Id == adjustment.DocumentId)
            .Select(x => x.AdjustsDocumentId).SingleAsync());
        Assert.Equal(2, await seed.Set<LedgerEntry>().CountAsync(x => x.DocumentId == adjustment.DocumentId));

        var update = await Assert.ThrowsAsync<SqlException>(() =>
            seed.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.LedgerEntries SET AmountRial = 1 WHERE DocumentId = {posted.DocumentId};"));
        Assert.Equal(51041, update.Number);
        var updateHeader = await Assert.ThrowsAsync<SqlException>(() =>
            seed.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.LedgerDocuments SET EventKey = 'test:invalid-edit' WHERE Id = {posted.DocumentId};"));
        Assert.Equal(51040, updateHeader.Number);
        var deleteLine = await Assert.ThrowsAsync<SqlException>(() =>
            seed.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.LedgerEntries WHERE DocumentId = {posted.DocumentId};"));
        Assert.Equal(51041, deleteLine.Number);
        var deleteHeader = await Assert.ThrowsAsync<SqlException>(() =>
            seed.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.LedgerDocuments WHERE Id = {posted.DocumentId};"));
        Assert.Equal(547, deleteHeader.Number); // Existing children are protected by the FK even before the trigger.
        Assert.Equal(500L, await seed.Set<LedgerEntry>().Where(x => x.DocumentId == posted.DocumentId && x.Side == EntrySide.Credit)
            .Select(x => x.AmountRial).SingleAsync());
    }
}

