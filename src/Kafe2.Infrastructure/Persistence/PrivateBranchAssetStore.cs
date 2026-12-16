using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record PrivateBranchImage(string Mime, byte[] Body);

/// <summary>Encrypted local vault. Owners never provide file paths, and assets are never published as static files.</summary>
public sealed class PrivateBranchAssetStore(KafeDbContext db, TimeProvider clock, IDataProtectionProvider protection,
    string privateDirectory, string publicRoot) : IBranchEvidenceAssetCatalog
{
    private const int MaxBytes = 5 * 1024 * 1024;
    private readonly string root = ValidateRoot(privateDirectory, publicRoot);

    private sealed class AssetRow
    {
        public Guid OwnerId { get; set; }
        public string Mime { get; set; } = "";
        public int ByteCount { get; set; }
        public string BodySha256 { get; set; } = "";
    }

    public async Task<Guid?> SaveAsync(Guid owner, BranchEvidenceKind kind, Stream image, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (owner == Guid.Empty || !Enum.IsDefined(kind) || !await db.Users.AnyAsync(u => u.Id == owner && u.PhoneNumberConfirmed, ct))
            return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await image.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        var body = buffer.ToArray();
        try
        {
            var mime = Sniff(body);
            if (mime is null) return null;
            var id = Guid.NewGuid();
            var hash = Convert.ToHexString(SHA256.HashData(body));
            Directory.CreateDirectory(root);
            RefuseLinks(root);
            var path = PathFor(id);
            var sealedBody = Protect(owner, id).Protect(body);
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await file.WriteAsync(sealedBody, ct);
                await file.FlushAsync(ct);
            }
            // If persistence fails, the uniquely named encrypted orphan is not addressable by any user.
            // Retention cleanup is a separate trusted operation.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.PrivateEvidenceAssets (Id, OwnerId, Kind, Mime, ByteCount, BodySha256, StoredUtc)
                VALUES ({id},{owner},{(int)kind},{mime},{body.Length},{hash},{clock.GetUtcNow()})
                """, ct);
            return id;
        }
        finally { CryptographicOperations.ZeroMemory(body); }
    }

    public async Task<bool> IsVerifiedPrivateImageAsync(Guid owner, Guid asset, BranchEvidenceKind kind, CancellationToken ct)
    {
        if (owner == Guid.Empty || asset == Guid.Empty || !Enum.IsDefined(kind)) return false;
        if (!await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.PrivateEvidenceAssets WHERE Id={asset} AND OwnerId={owner} AND Kind={(int)kind}
            """).AnyAsync(x => x == 1, ct)) return false;
        var path = PathFor(asset);
        return File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    }

    public async Task<PrivateBranchImage?> OpenAsync(Guid actor, Guid branchId, Guid assetId, CancellationToken ct = default)
    {
        if (actor == Guid.Empty || branchId == Guid.Empty || assetId == Guid.Empty) return null;
        var access = new BranchAccessReader(db);
        if (!await access.CanOwnerReadAsync(actor, branchId, ct) &&
            !await access.HasScopedPermissionAsync(actor, branchId, "Branch.Admission", ct)) return null;
        var meta = await db.Database.SqlQuery<AssetRow>($"""
            SELECT a.OwnerId,a.Mime,a.ByteCount,a.BodySha256 FROM dbo.BranchEvidence e
            JOIN dbo.PrivateEvidenceAssets a ON a.Id=e.AssetId AND a.Kind=e.Kind
            JOIN dbo.Branches b ON b.Id=e.BranchId JOIN dbo.Businesses business ON business.Id=b.BusinessId
            WHERE e.BranchId={branchId} AND a.Id={assetId} AND a.OwnerId=business.OwnerId
            """).SingleOrDefaultAsync(ct);
        if (meta is null) return null;
        var path = PathFor(assetId);
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        if (file.Length is <= 0 or > MaxBytes + 4096) return null;
        var protectedBytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(protectedBytes, ct);
        byte[] body;
        try { body = Protect(meta.OwnerId, assetId).Unprotect(protectedBytes); }
        catch (CryptographicException) { return null; }
        if (body.Length != meta.ByteCount || Sniff(body) != meta.Mime ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(body), Convert.FromHexString(meta.BodySha256)))
        {
            CryptographicOperations.ZeroMemory(body);
            return null;
        }
        return new(meta.Mime, body);
    }

    private IDataProtector Protect(Guid owner, Guid asset) =>
        protection.CreateProtector("KAFE2","branch-evidence-file","v1",owner.ToString("N"),asset.ToString("N"));
    private string PathFor(Guid id)
    {
        RefuseLinks(root);
        return Path.Combine(root, id.ToString("N") + ".sealed");
    }
    private static string ValidateRoot(string directory, string pub)
    {
        if (!Path.IsPathFullyQualified(directory) || !Path.IsPathFullyQualified(pub))
            throw new ArgumentException("Vault and web root must be absolute.");
        var actual = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var exposed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pub));
        if (string.Equals(actual, exposed, StringComparison.OrdinalIgnoreCase) ||
            actual.StartsWith(exposed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(actual, Path.GetPathRoot(actual), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The private vault cannot be a web directory.");
        RefuseLinks(actual);
        return actual;
    }
    private static void RefuseLinks(string fullPath)
    {
        for (var dir = new DirectoryInfo(fullPath); dir is not null; dir = dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Private vault must not traverse a symbolic link.");
    }
    private static string? Sniff(ReadOnlySpan<byte> b)
    {
        ReadOnlySpan<byte> png = [137,80,78,71,13,10,26,10];
        if (b.Length >= 33 && b.StartsWith(png) && b.Slice(12, 4).SequenceEqual("IHDR"u8)) return "image/png";
        if (b.Length >= 8 && b[0] == 255 && b[1] == 216 && b[2] == 255 && b[^2] == 255 && b[^1] == 217)
            return "image/jpeg";
        return null;
    }
}