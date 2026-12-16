using System.Collections.Concurrent;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record SupportInput(string Action,Guid? Thread,string? Subject,string? Message,int? Stars,string? ImagePng,Guid? Attachment,string? Team=null);
    private static readonly ConcurrentDictionary<string,IDataProtectionProvider> SupportProviders=new(StringComparer.Ordinal);

    internal static async Task<IResult> Chat(KafeDbContext core,Guid actor,string? staffRole,SupportInput input,CancellationToken ct)
    {
        if(input.Action is not ("open" or "read" or "reply" or "close" or "rate" or "queue" or "route" or "download"))return Results.BadRequest();
        if(staffRole is not (null or "Manager")||staffRole is null&&input.Action is ("queue" or "route")||
            staffRole is not null&&input.Action is "open" or "rate")return Results.StatusCode(403);
        if(input.Action is not ("open" or "queue") && (input.Thread is not { } valid || valid==Guid.Empty))return Results.BadRequest();
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.SupportChat&&f.Enabled,ct))
            return Results.StatusCode(409);
        if(staffRole is not null&&!await HelpAccess(db,actor,ct))return Results.StatusCode(403);
        if(input.Action=="queue")return await SupportQueue(db,input.Team,ct);
        if(input.Action=="route")return await RouteSupport(db,actor,input.Thread!.Value,input.Team,ct);
        var provider=GetSupportProvider(db.Database.GetDbConnection().Database);
        var writer=new SyntheticSupportWriter(db,provider,TimeProvider.System);
        var tid=input.Thread.GetValueOrDefault();
        if(input.Action is "read" or "download")
        {
            var read=await writer.ReadAsync(actor,tid,ct);
            if(read.Outcome==SyntheticSupportOutcome.Found)
            {
                if(input.Action=="download")return await ReadTestPng(db,provider,tid,input.Attachment.GetValueOrDefault(),ct);
                var ids=read.Messages!.Select(x=>x.Id).ToArray();
                var attachments=await db.Set<GrowthSupportAttachment>().AsNoTracking()
                    .Where(a=>ids.Contains(a.MessageId)&&a.Approved&&a.MediaType=="image/png")
                    .Select(x=>new {x.Id,x.MessageId,x.SizeBytes}).Take(50).ToListAsync(ct);
                return Results.Ok(new {preview=true,messages=read.Messages,attachments});
            }
            return ChatOutcome(new(read.Outcome));
        }
        var result=input.Action switch {
            "open" => await writer.OpenAsync(actor,input.Subject??"",ct),
            "reply" => string.IsNullOrEmpty(input.ImagePng)? await writer.AppendAsync(actor,tid,input.Message??"",ct:ct) :
                await AddTestPng(db,writer,provider,actor,tid,input.Message??"",input.ImagePng,ct),
            "close" => await writer.CloseAsync(actor,tid,ct),
            "rate" => await writer.RateAsync(actor,tid,input.Stars??0,ct),
            _=>new(SyntheticSupportOutcome.Invalid)
        };
        if(input.Action=="reply"&&result.Outcome==SyntheticSupportOutcome.Closed)return Results.Conflict();
        return ChatOutcome(result);
    }

    private static IResult ChatOutcome(SyntheticSupportResult r)=>r.Outcome switch {
        SyntheticSupportOutcome.Created or SyntheticSupportOutcome.Replayed or SyntheticSupportOutcome.Recorded or SyntheticSupportOutcome.Closed =>
            Results.Ok(new {preview=true,id=r.Id,status=r.Outcome.ToString()}),
        SyntheticSupportOutcome.Missing or SyntheticSupportOutcome.Forbidden=>Results.NotFound(),
        SyntheticSupportOutcome.Disabled=>Results.StatusCode(409),
        _=>Results.BadRequest()
    };

    private static async Task<bool> HelpAccess(KafeGrowthDbContext db,Guid actor,CancellationToken ct)=>
        await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
               WHERE s.UserId={actor} AND p.PermissionKey='Support.Reply' AND s.CityId IS NULL AND s.BranchId IS NULL
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;

    private static IDataProtectionProvider GetSupportProvider(string name)
    {
        if(!OperatingSystem.IsWindows()||!System.Text.RegularExpressions.Regex.IsMatch(name,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("Preview key storage is unavailable.");
        return SupportProviders.GetOrAdd(name,CreateLocalSupportProvider);
    }

    private static IDataProtectionProvider CreateLocalSupportProvider(string name)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrWhiteSpace(local))throw new InvalidOperationException("Local preview key folder is unavailable.");
        var keys=new DirectoryInfo(Path.Combine(local,"Kafe2","GrowthPreviewSupportKeys",name));
        return DataProtectionProvider.Create(keys,b=>{if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();b.SetApplicationName("Kafe2.GrowthPreview.Support."+name).ProtectKeysWithDpapi();});
    }
}

