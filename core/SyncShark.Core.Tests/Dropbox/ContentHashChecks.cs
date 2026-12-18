using System.Security.Cryptography;
using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class ContentHashChecks
{
    public static Task Run()
    {
        var block = new byte[ContentHash.DropboxBlockSize]; byte[] tail = [1];
        var expected = SHA256.HashData(SHA256.HashData(block).Concat(SHA256.HashData(tail)).ToArray());
        using var h = new ContentHash(); h.Append(block.AsSpan(0,1)); h.Append(block.AsSpan(1)); h.Append(tail);
        Check.Require(h.Finish() == Convert.ToHexString(expected).ToLowerInvariant(), "digest depends on append boundaries");
        return Task.CompletedTask;
    }
}
