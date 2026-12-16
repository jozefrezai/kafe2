using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticSupportOutcome { Disabled, Missing, Forbidden, Invalid, Closed, Replayed, Created, Recorded, Found }
public sealed record SyntheticSupportResult(SyntheticSupportOutcome Outcome,Guid? Id=null);
public sealed record SupportMessageView(Guid Id,string Text,DateTimeOffset SentUtc,int AttachmentCount);
public sealed record SyntheticSupportRead(SyntheticSupportOutcome Outcome,IReadOnlyList<SupportMessageView>? Messages=null);
public sealed record VettedSupportAttachment(Guid PrivateObjectId,string MediaType,long SizeBytes,bool InspectionPassed);

/// <summary>Local-only private support proof. Its caller must already be authenticated and attachment bytes must be independently vetted.</summary>
public sealed class SyntheticSupportWriter(KafeGrowthDbContext db,IDataProtectionProvider protection,TimeProvider clock)
{
    public async Task<SyntheticSupportResult> OpenAsync(Guid customer,string subject,CancellationToken ct=default)
    {
        if(!Allowed()||!await Enabled(ct))return new(SyntheticSupportOutcome.Disabled);
        if(customer==Guid.Empty||string.IsNullOrWhiteSpace(subject)||subject.Length>150||subject.Any(char.IsControl))
            return new(SyntheticSupportOutcome.Invalid);
        EnsureFresh();
        if(!await db.Set<V1CustomerReference>().AsNoTracking().AnyAsync(x=>x.Id==customer,ct))return new(SyntheticSupportOutcome.Missing);
        var thread=new GrowthSupportThread {Id=Guid.NewGuid(),CustomerId=customer,Subject=subject.Trim(),OpenedUtc=clock.GetUtcNow()};
        db.Add(thread);await db.SaveChangesAsync(ct);
        return new(SyntheticSupportOutcome.Created,thread.Id);
    }

    public async Task<SyntheticSupportResult> AppendAsync(Guid actor,Guid threadId,string body,
        VettedSupportAttachment? attachment=null,CancellationToken ct=default)
    {
        if(!Allowed()||!await Enabled(ct))return new(SyntheticSupportOutcome.Disabled);
        if(actor==Guid.Empty||threadId==Guid.Empty||string.IsNullOrWhiteSpace(body)||Encoding.UTF8.GetByteCount(body)>22000)
            return new(SyntheticSupportOutcome.Invalid);
        if(attachment is not null&&(!attachment.InspectionPassed||attachment.PrivateObjectId==Guid.Empty||
            attachment.SizeBytes is <1 or >20000000||attachment.MediaType is not ("image/jpeg" or "image/png" or "application/pdf")))
            return new(SyntheticSupportOutcome.Invalid);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await Lock(threadId,ct))return new(SyntheticSupportOutcome.Missing);
        var thread=await db.Set<GrowthSupportThread>().AsNoTracking().SingleAsync(t=>t.Id==threadId,ct);
        if(!await Authorized(actor,thread,ct))return new(SyntheticSupportOutcome.Forbidden);
        if(thread.ClosedUtc.HasValue)return new(SyntheticSupportOutcome.Closed);
        var message=new GrowthSupportMessage {Id=Guid.NewGuid(),ThreadId=threadId,AuthorId=actor,
            ProtectedBody=Protector(threadId).Protect(Encoding.UTF8.GetBytes(body)),CreatedUtc=clock.GetUtcNow()};
        db.Add(message);
        if(attachment is not null)db.Add(new GrowthSupportAttachment {Id=Guid.NewGuid(),MessageId=message.Id,
            PrivateStorageKey="support:"+attachment.PrivateObjectId.ToString("N"),MediaType=attachment.MediaType,SizeBytes=attachment.SizeBytes,Approved=true});
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticSupportOutcome.Recorded,message.Id);
    }

    public async Task<SyntheticSupportRead> ReadAsync(Guid actor,Guid threadId,CancellationToken ct=default)
    {
        if(!Allowed()||!await Enabled(ct))return new(SyntheticSupportOutcome.Disabled);
        var thread=await db.Set<GrowthSupportThread>().AsNoTracking().SingleOrDefaultAsync(x=>x.Id==threadId,ct);
        if(thread is null)return new(SyntheticSupportOutcome.Missing);
        if(!await Authorized(actor,thread,ct))return new(SyntheticSupportOutcome.Forbidden);
        var rows=await db.Set<GrowthSupportMessage>().AsNoTracking().Where(x=>x.ThreadId==threadId).OrderByDescending(x=>x.CreatedUtc).ThenBy(x=>x.Id).Take(100)
            .Select(m=>new{m.Id,m.ProtectedBody,m.CreatedUtc,Files=db.Set<GrowthSupportAttachment>().Count(x=>x.MessageId==m.Id&&x.Approved)}).ToListAsync(ct);
        try
        {
            var protector=Protector(threadId);
            return new(SyntheticSupportOutcome.Found,rows.Select(m=>new SupportMessageView(m.Id,
                Encoding.UTF8.GetString(protector.Unprotect(m.ProtectedBody)),m.CreatedUtc,m.Files)).ToArray());
        }
        catch(CryptographicException){return new(SyntheticSupportOutcome.Invalid);}
    }

    public async Task<SyntheticSupportResult> CloseAsync(Guid actor,Guid threadId,CancellationToken ct=default)
    {
        if(!Allowed()||!await Enabled(ct))return new(SyntheticSupportOutcome.Disabled);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await Lock(threadId,ct))return new(SyntheticSupportOutcome.Missing);
        var thread=await db.Set<GrowthSupportThread>().SingleAsync(t=>t.Id==threadId,ct);
        if(!await Authorized(actor,thread,ct))return new(SyntheticSupportOutcome.Forbidden);
        if(thread.ClosedUtc.HasValue)return new(SyntheticSupportOutcome.Replayed,threadId);
        thread.ClosedUtc=clock.GetUtcNow();
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticSupportOutcome.Closed,threadId);
    }

    public async Task<SyntheticSupportResult> RateAsync(Guid customer,Guid threadId,int stars,CancellationToken ct=default)
    {
        if(!Allowed()||!await Enabled(ct))return new(SyntheticSupportOutcome.Disabled);
        if(stars is <1 or >5)return new(SyntheticSupportOutcome.Invalid);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await Lock(threadId,ct))return new(SyntheticSupportOutcome.Missing);
        var thread=await db.Set<GrowthSupportThread>().AsNoTracking().SingleAsync(t=>t.Id==threadId,ct);
        if(thread.CustomerId!=customer)return new(SyntheticSupportOutcome.Forbidden);
        if(thread.ClosedUtc is null)return new(SyntheticSupportOutcome.Invalid);
        if(await db.Set<GrowthSupportReview>().AsNoTracking().AnyAsync(x=>x.ThreadId==threadId,ct))
            return new(SyntheticSupportOutcome.Replayed,threadId);
        db.Add(new GrowthSupportReview {ThreadId=threadId,CustomerId=customer,Stars=stars,SubmittedUtc=clock.GetUtcNow()});
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticSupportOutcome.Recorded,threadId);
    }

    private IDataProtector Protector(Guid thread)=>protection.CreateProtector("Kafe2.Growth.Support.v1",thread.ToString("N"));
    private Task<bool> Enabled(CancellationToken ct)=>db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.SupportChat&&f.Enabled,ct);
    private async Task<bool> Authorized(Guid actor,GrowthSupportThread thread,CancellationToken ct)
    {
        if(actor==Guid.Empty)return false;
        if(actor==thread.CustomerId)return true;
        return await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
              WHERE s.UserId={actor} AND s.CityId IS NULL AND s.BranchId IS NULL AND p.PermissionKey='Support.Reply'
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
    }
    private async Task<bool> Lock(Guid id,CancellationToken ct)=>
        (await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.GrowthSupportThreads WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}
            """).SingleOrDefaultAsync(ct))==id;
    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

