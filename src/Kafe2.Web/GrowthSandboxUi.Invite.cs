using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using QRCoder;

internal static partial class GrowthSandboxUi
{
    internal sealed record InviteAction(string Action,string? Value);
    private const string InviteProgram="referral-attribution-v2";
    internal static async Task<IResult> Invite(KafeDbContext core,Guid customer,InviteAction input,CancellationToken ct)
    {
        if(input.Action is not ("issue" or "code" or "link" or "qr"))return Results.BadRequest();
        if(input.Action=="issue" && !string.IsNullOrEmpty(input.Value))return Results.BadRequest();
        var value=input.Value?.Trim().ToUpperInvariant()??"";
        if(input.Action=="qr"&&value.StartsWith("K2Q-",StringComparison.Ordinal))value=value[4..];
        if(input.Action!="issue" && !Regex.IsMatch(value,
            input.Action=="code"?@"\AK2-[A-F0-9]{12}\z":@"\A[A-F0-9]{40}\z",RegexOptions.CultureInvariant))return Results.BadRequest();
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.Referrals&&f.Enabled,ct))
            return Results.StatusCode(409);
        var program=await db.Set<RewardProgram>().AsNoTracking()
            .Where(p=>p.Code==InviteProgram&&p.Kind==RewardProgramKind.Referral&&p.Enabled&&p.BranchId==null)
            .Select(p=>p.Id).SingleOrDefaultAsync(ct);
        if(program==Guid.Empty)return Results.StatusCode(409);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var id=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={customer}
            """).SingleOrDefaultAsync(ct);
        if(id!=customer)return Results.Unauthorized();
        var now=TimeProvider.System.GetUtcNow();
        var codes=db.Set<ReferralCode>();
        if(input.Action=="issue")
        {
            if(await codes.CountAsync(c=>c.ReferrerId==id&&c.ProgramId==program&&c.RevokedUtc==null&&
                (c.ExpiresUtc==null||c.ExpiresUtc>now),ct)>=3)return Results.StatusCode(429);
            var code="K2-"+RandomNumberGenerator.GetHexString(12);
            var link=RandomNumberGenerator.GetHexString(40);
            var qr=RandomNumberGenerator.GetHexString(40);
            var expires=now.AddDays(14);
            var qrPath="/growth-v2.html#invite-qr="+qr;
            // Relative fragments keep invite tokens out of HTTP request URIs and referrers.
            using var qrData=QRCodeGenerator.GenerateQrCode("K2Q-"+qr,QRCodeGenerator.ECCLevel.M);
            using var renderer=new PngByteQRCode(qrData);
            var qrPng=Convert.ToBase64String(renderer.GetGraphic(6));
            codes.Add(new ReferralCode {Id=Guid.NewGuid(),ProgramId=program,ReferrerId=id,Code=code,
                LinkTokenDigest=InviteDigest(link),QrTokenDigest=InviteDigest(qr),CreatedUtc=now,ExpiresUtc=expires});
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return Results.Ok(new {code,expires,link="/growth-v2.html#invite-link="+link,qrPath,qrPng,preview=true});
        }
        var channel=input.Action switch {"code"=>ReferralChannel.Code,"link"=>ReferralChannel.Link,_=>ReferralChannel.Qr};
        var digest=InviteDigest(value);
        var chosen=await codes.AsNoTracking().SingleOrDefaultAsync(c=>c.ProgramId==program&&c.CreatedUtc<=now&&
            c.RevokedUtc==null&&(c.ExpiresUtc==null||c.ExpiresUtc>now)&&
            (channel==ReferralChannel.Code&&c.Code==value||channel==ReferralChannel.Link&&c.LinkTokenDigest==digest||
              channel==ReferralChannel.Qr&&c.QrTokenDigest==digest),ct);
        if(chosen is null||chosen.ReferrerId==customer)return Results.BadRequest();
        var attributions=db.Set<ReferralAttribution>();
        var prior=await attributions.AsNoTracking().SingleOrDefaultAsync(a=>a.ProgramId==program&&a.RecipientId==customer,ct);
        if(prior is not null)return prior.CodeId==chosen.Id ? Results.Ok(new {recorded=true,preview=true}) : Results.Conflict();
        attributions.Add(new ReferralAttribution {Id=Guid.NewGuid(),ProgramId=program,CodeId=chosen.Id,ReferrerId=chosen.ReferrerId,
            RecipientId=customer,Channel=channel,AttributedUtc=now});
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Results.Ok(new {recorded=true,preview=true});
    }
    private static string InviteDigest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
}

