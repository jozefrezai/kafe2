using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Domain.Trading;

namespace Kafe2.Infrastructure.Persistence;

// Separate key from the verification digest, provisioned only to the loopback preview.
public sealed class PreviewVisitCodeDeriver
{
    private readonly byte[] key;
    public PreviewVisitCodeDeriver(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != 32) throw new ArgumentException("Expected 32-byte derivation key.");
        this.key = key.ToArray();
    }
    // UUIDv8 marks an opt-in derived row; old random UUIDv4 rows can never qualify by coincidence.
    public static bool IsDerivedRow(Guid id) => (id.ToByteArray()[7] & 0xF0) == 0x80;
    public Guid NewRowId()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        return new Guid(bytes);
    }
    public string Derive(Guid booking, EntryCredentialKind kind, Guid row)
    {
        var input = Encoding.ASCII.GetBytes($"kafe2:preview-visit-derived:v1:{booking:N}:{(int)kind}:{row:N}");
        var mac = HMACSHA256.HashData(key, input);
        return kind switch
        {
            EntryCredentialKind.Qr => Convert.ToHexString(mac),
            EntryCredentialKind.ShortCode => (BinaryPrimitives.ReadUInt64BigEndian(mac) % 1_000_000)
                .ToString("D6", CultureInfo.InvariantCulture),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }
}
