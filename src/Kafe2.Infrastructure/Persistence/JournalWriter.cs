using System.Data;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public sealed record JournalLine(Guid AccountId, EntrySide Side, long AmountRial);
public sealed record PostJournal(string EventKey, Guid? PurchaseId, Guid? AdjustsDocumentId,
    DateTimeOffset CreatedUtc, IReadOnlyList<JournalLine> Lines);
public sealed record JournalReceipt(Guid DocumentId, bool Replayed);

/// <summary>Posts an entire balanced event in one local SQL transaction; callers authorize ownership and scope.</summary>
public sealed class JournalWriter(KafeDbContext db)
{
    public async Task<JournalReceipt> PostAsync(PostJournal request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.EventKey) || request.EventKey.Length > 160 ||
            request.EventKey.Any(ch => !(ch is >= 'a' and <= 'z' or >= '0' and <= '9' or ':' or '-' or '/' or '_')))
            throw new ArgumentException("Event key must be a canonical lowercase identifier.", nameof(request));
        if (request.CreatedUtc.Offset != TimeSpan.Zero || request.CreatedUtc == default ||
            request.PurchaseId == Guid.Empty || request.AdjustsDocumentId == Guid.Empty || request.Lines is null)
            throw new ArgumentException("Invalid journal metadata.", nameof(request));

        var lines = request.Lines.ToArray();
        if (lines.Length is < 2 or > 200 || lines.Any(x => x is null || x.AccountId == Guid.Empty ||
            x.AmountRial <= 0 || x.Side is not (EntrySide.Debit or EntrySide.Credit)))
            throw new ArgumentException("Invalid journal lines.", nameof(request));
        var debits = lines.Where(x => x.Side == EntrySide.Debit).Sum(x => (decimal)x.AmountRial);
        var credits = lines.Where(x => x.Side == EntrySide.Credit).Sum(x => (decimal)x.AmountRial);
        if (debits != credits)
            throw new InvalidOperationException("Journal debits and credits must balance.");
        Array.Sort(lines, (a, b) => (a.AccountId, a.Side, a.AmountRial).CompareTo((b.AccountId, b.Side, b.AmountRial)));

        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Journal posting requires its own clean unit of work.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.EventKey)));
        var locked = await ScalarAsync(
            "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource=@value, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000; SELECT @result;",
            "journal:" + digest, DbType.String, ct);
        if (locked is not int result || result < 0)
            throw new TimeoutException("Could not serialize journal event.");

        var prior = await db.Set<LedgerDocument>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.EventKey == request.EventKey, ct);
        if (prior is not null)
        {
            var priorLines = await db.Set<LedgerEntry>().AsNoTracking().Where(x => x.DocumentId == prior.Id)
                .OrderBy(x => x.LineNumber).Select(x => new JournalLine(x.AccountId, x.Side, x.AmountRial)).ToListAsync(ct);
            if (prior.PurchaseId != request.PurchaseId || prior.AdjustsDocumentId != request.AdjustsDocumentId ||
                !priorLines.SequenceEqual(lines))
                throw new InvalidOperationException("Journal event key was reused with different financial data.");
            await tx.CommitAsync(ct);
            return new(prior.Id, true);
        }

        if (request.AdjustsDocumentId is { } original)
        {
            var adjustmentTarget = await db.Set<LedgerDocument>().AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == original, ct);
            if (adjustmentTarget is null || adjustmentTarget.PurchaseId != request.PurchaseId)
                throw new InvalidOperationException("The adjustment must reference an existing document for the same purchase.");
        }
        foreach (var accountId in lines.Select(x => x.AccountId).Distinct()) // Lines already sorted: single lock order.
        {
            if (await ScalarAsync("SELECT Id FROM dbo.LedgerAccounts WITH (UPDLOCK,HOLDLOCK) WHERE Id=@value;",
                accountId, DbType.Guid, ct) is not Guid)
                throw new InvalidOperationException("Unknown ledger account.");
        }

        var documentId = Guid.NewGuid();
        db.Add(new LedgerDocument { Id = documentId, EventKey = request.EventKey, PurchaseId = request.PurchaseId,
            AdjustsDocumentId = request.AdjustsDocumentId, CreatedUtc = request.CreatedUtc });
        for (var i = 0; i < lines.Length; i++)
            db.Add(new LedgerEntry { DocumentId = documentId, LineNumber = i + 1, AccountId = lines[i].AccountId,
                Side = lines[i].Side, AmountRial = lines[i].AmountRial });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(documentId, false);
    }

    private async Task<object?> ScalarAsync(string sql, object value, DbType type, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = sql;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@value";
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
        return await command.ExecuteScalarAsync(ct);
    }
}
