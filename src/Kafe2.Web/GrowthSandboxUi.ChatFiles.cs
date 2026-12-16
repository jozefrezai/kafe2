using System.Buffers.Binary;
using System.Security.Cryptography;
using Kafe2.Infrastructure.Growth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    private const int SupportPngLimit=120_000;
    private static async Task<SyntheticSupportResult> AddTestPng(KafeGrowthDbContext db,SyntheticSupportWriter writer,
        IDataProtectionProvider provider,Guid actor,Guid thread,string body,string encoded,CancellationToken ct)
    {
        if(encoded.Length>160_000)return new(SyntheticSupportOutcome.Invalid);
        byte[] bytes;
        try{bytes=Convert.FromBase64String(encoded);}catch(FormatException){return new(SyntheticSupportOutcome.Invalid);}
        if(!PreviewPng(bytes))return new(SyntheticSupportOutcome.Invalid);
        var access=await writer.ReadAsync(actor,thread,ct);
        if(access.Outcome!=SyntheticSupportOutcome.Found)return new(access.Outcome);
        var objectId=Guid.NewGuid();
        var dir=SupportAttachmentHome(db.Database.GetDbConnection().Database);
        var path=Path.Combine(dir.FullName,objectId.ToString("N")+".dat");
        var protectedBytes=provider.CreateProtector("Kafe2.Growth.Support.Files.v1",thread.ToString("N"),objectId.ToString("N")).Protect(bytes);
        await using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,true))
           await stream.WriteAsync(protectedBytes,ct);
        var result=await writer.AppendAsync(actor,thread,body,new(objectId,"image/png",bytes.Length,true),ct);
        if(result.Outcome!=SyntheticSupportOutcome.Recorded)File.Delete(path);
        return result;
    }
    private static async Task<IResult> ReadTestPng(KafeGrowthDbContext db,IDataProtectionProvider provider,
        Guid thread,Guid attachment,CancellationToken ct)
    {
        if(attachment==Guid.Empty)return Results.BadRequest();
        var meta=await(from a in db.Set<GrowthSupportAttachment>().AsNoTracking()
            join m in db.Set<GrowthSupportMessage>().AsNoTracking() on a.MessageId equals m.Id
            where m.ThreadId==thread&&a.Id==attachment&&a.Approved&&a.MediaType=="image/png"
            select new {a.PrivateStorageKey,a.SizeBytes}).SingleOrDefaultAsync(ct);
        if(meta is null||meta.SizeBytes is <1 or >SupportPngLimit||!meta.PrivateStorageKey.StartsWith("support:",StringComparison.Ordinal)||
            !Guid.TryParseExact(meta.PrivateStorageKey.AsSpan(8),"N",out var key))return Results.NotFound();
        var dir=SupportAttachmentHome(db.Database.GetDbConnection().Database);
        var path=Path.Combine(dir.FullName,key.ToString("N")+".dat");
        try{
            var file=new FileInfo(path);
            if(!file.Exists||file.Length>SupportPngLimit+2048||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return Results.NotFound();
            var decoded=provider.CreateProtector("Kafe2.Growth.Support.Files.v1",thread.ToString("N"),key.ToString("N"))
                .Unprotect(await File.ReadAllBytesAsync(path,ct));
            if(decoded.Length!=meta.SizeBytes||!PreviewPng(decoded))return Results.NotFound();
            return Results.File(decoded,"image/png","kafeyab-support.png");
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException){return Results.NotFound();}
    }
    private static DirectoryInfo SupportAttachmentHome(string database)
    {
        if(!OperatingSystem.IsWindows()||!System.Text.RegularExpressions.Regex.IsMatch(database,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("Attachment storage is disabled.");
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrWhiteSpace(local))throw new InvalidOperationException("Local attachment folder is unavailable.");
        var d=Directory.CreateDirectory(Path.Combine(local,"Kafe2","GrowthPreviewSupportFiles",database));
        for(var p=d;p is not null&&p.FullName.Length>local.Length;p=p.Parent)
            if(p.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("Attachment redirects are not allowed.");
        return d;
    }
    private static bool PreviewPng(ReadOnlySpan<byte> b)
    {
        ReadOnlySpan<byte> magic=[137,80,78,71,13,10,26,10];
        if(b.Length is <45 or >SupportPngLimit||!b[..8].SequenceEqual(magic))return false;
        var n=8;var chunks=0;bool pixels=false;
        while(n<=b.Length-12&&chunks++<120)
        {
            var size=BinaryPrimitives.ReadUInt32BigEndian(b[n..]);
            if(size>(uint)(b.Length-n-12))return false;
            var len=(int)size;
            var type=b.Slice(n+4,4);
            var checksum=BinaryPrimitives.ReadUInt32BigEndian(b[(n+8+len)..]);
            var crc=0xffffffffu;
            foreach(var value in b.Slice(n+4,4+len))
            {
                crc^=value;
                for(var bit=0;bit<8;bit++)crc=(crc&1)!=0?(crc>>1)^0xedb88320u:crc>>1;
            }
            if((~crc)!=checksum)return false;
            if(chunks==1)
            {
                if(!type.SequenceEqual("IHDR"u8)||len!=13)return false;
                var w=BinaryPrimitives.ReadUInt32BigEndian(b[(n+8)..]);var h=BinaryPrimitives.ReadUInt32BigEndian(b[(n+12)..]);
                if(w is <1 or >900||h is <1 or >900||w*h>720000||b[n+18]!=0||b[n+19]!=0||b[n+20]!=0)return false;
            }
            else if(type.SequenceEqual("IDAT"u8)&&len>0)pixels=true;
            else if(type.SequenceEqual("IEND"u8))return pixels&&len==0&&n+12==b.Length;
            else if(type.SequenceEqual("IHDR"u8)||type.SequenceEqual("acTL"u8))return false;
            n+=len+12;
        }
        return false;
    }
}

