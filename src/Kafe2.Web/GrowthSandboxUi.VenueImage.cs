using System.Security.Cryptography;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    private const string PreviewVideoPrefix="preview-sample-video:"; private const string PreviewImagePrefix="preview-image:";
    private static async Task<bool> StoreVenueTestImage(KafeGrowthDbContext db,Guid branch,Guid asset,string data,CancellationToken ct)
    {
        if(data.Length>160000)return false;
        byte[] body;
        try{body=Convert.FromBase64String(data);}catch(FormatException){return false;}
        if(!PreviewPng(body))return false;
        var name=db.Database.GetDbConnection().Database;
        var folder=VenueImageHome(name);
        var cipher=GetSupportProvider(name).CreateProtector("Kafe2.Growth.VenueImage.v1",branch.ToString("N"),asset.ToString("N")).Protect(body);
        var file=Path.Combine(folder.FullName,asset.ToString("N")+".dat");
        await using var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,true);
        await stream.WriteAsync(cipher,ct);
        return true;
    }
    internal static async Task<IResult> VenueImage(KafeDbContext core,Guid branch,Guid asset,CancellationToken ct)
    {
        if(branch==Guid.Empty||asset==Guid.Empty||await new PublicBranchReader(core).FindAsync(branch,ct) is null)return Results.NotFound();
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.DynamicProfiles&&x.Enabled,ct))
            return Results.NotFound();
        var videoStorage=PreviewVideoPrefix+asset.ToString("N");
        if(await db.Set<BranchMediaAsset>().AsNoTracking().AnyAsync(m=>m.Id==asset&&m.BranchId==branch&&m.StorageKey==videoStorage&&
            m.Review==VenueMediaReview.Approved&&m.DurationSeconds==2&&m.Kind==VenueMediaKind.Video,ct))
        {
            return Results.File(Convert.FromBase64String(VenueVideoBase64),"video/mp4",enableRangeProcessing:true);
        }
        var storage=PreviewImagePrefix+asset.ToString("N");
        if(!await db.Set<BranchMediaAsset>().AsNoTracking().AnyAsync(m=>m.Id==asset&&m.BranchId==branch&&m.StorageKey==storage&&
            m.Review==VenueMediaReview.Approved&&(m.Kind==VenueMediaKind.Photo||m.Kind==VenueMediaKind.Panorama),ct))return Results.NotFound();
        var name=db.Database.GetDbConnection().Database;
        var dir=VenueImageHome(name);
        var file=new FileInfo(Path.Combine(dir.FullName,asset.ToString("N")+".dat"));
        try{
            if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||file.Length>SupportPngLimit+2048)return Results.NotFound();
            var body=GetSupportProvider(name).CreateProtector("Kafe2.Growth.VenueImage.v1",branch.ToString("N"),asset.ToString("N"))
                .Unprotect(await File.ReadAllBytesAsync(file.FullName,ct));
            return PreviewPng(body)?Results.File(body,"image/png"):Results.NotFound();
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or CryptographicException){return Results.NotFound();}
    }
    private static DirectoryInfo VenueImageHome(string database)
    {
        if(!OperatingSystem.IsWindows()||!System.Text.RegularExpressions.Regex.IsMatch(database,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("Preview image storage is not authorized.");
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrWhiteSpace(local))throw new InvalidOperationException("No local test image storage.");
        var folder=Directory.CreateDirectory(Path.Combine(local,"Kafe2","GrowthPreviewVenueImages",database));
        for(var p=folder;p is not null&&p.FullName.Length>local.Length;p=p.Parent)
            if(p.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("Preview image redirects are not allowed.");
        return folder;
    }
}

