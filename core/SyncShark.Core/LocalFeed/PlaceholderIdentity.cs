using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FileVersion = (string Rev, string Hash, long Size);

namespace SyncShark.Core.LocalFeed;

/// <summary>The bytes that mark a Cloud Files placeholder as ours and name the remote version of a file.</summary>
internal static class PlaceholderIdentity
{
    // cfapi.h: CF_PLACEHOLDER_MAX_FILE_IDENTITY_LENGTH; Dropbox content hashes are hex SHA-256.
    internal const int MaxLength = 4096;
    private const int HashChars = SHA256.HashSizeInBytes * 2;
    internal static ReadOnlySpan<byte> Marker => "SyncShark\0"u8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static int Header => Marker.Length + sizeof(long) + sizeof(ushort) + HashChars;

    /// <summary>Folders carry the provider marker alone; files also carry their exact remote version.</summary>
    public static byte[] Format(FileVersion? file)
    {
        if (file is not {} version) return Marker.ToArray();
        if (version.Size < 0 || string.IsNullOrWhiteSpace(version.Rev) || version.Hash?.Length != HashChars || !version.Hash.All(char.IsAsciiHexDigit))
            throw new ArgumentException(null, nameof(version));
        int length = Utf8.GetByteCount(version.Rev);
        if (length > MaxLength - Header) throw new ArgumentOutOfRangeException(nameof(version));
        byte[] blob = new byte[Header + length];
        Marker.CopyTo(blob);
        BinaryPrimitives.WriteInt64LittleEndian(blob.AsSpan(Marker.Length), version.Size);
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(Marker.Length + sizeof(long)), (ushort)length);
        Encoding.ASCII.GetBytes(version.Hash, blob.AsSpan(Header - HashChars));
        Utf8.GetBytes(version.Rev, blob.AsSpan(Header));
        return blob;
    }
    /// <summary>Rejects incomplete and foreign identities without opening content.</summary>
    public static bool TryParse(ReadOnlySpan<byte> blob, out FileVersion version)
    {
        version = default;
        if (blob.Length <= Header || blob.Length > MaxLength || !blob.StartsWith(Marker) ||
            BinaryPrimitives.ReadUInt16LittleEndian(blob[(Marker.Length + sizeof(long))..]) != blob.Length - Header) return false;
        long size = BinaryPrimitives.ReadInt64LittleEndian(blob[Marker.Length..]);
        string hash = Encoding.ASCII.GetString(blob.Slice(Header - HashChars, HashChars));
        if (size < 0 || !hash.All(char.IsAsciiHexDigit)) return false;
        string rev;
        try { rev = Utf8.GetString(blob[Header..]); } catch (DecoderFallbackException) { return false; }
        if (string.IsNullOrWhiteSpace(rev)) return false;
        version = (rev, hash, size); return true;
    }
}
