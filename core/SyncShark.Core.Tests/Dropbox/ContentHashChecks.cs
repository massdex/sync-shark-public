using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;

internal static class ContentHashChecks
{
    public static Task Run()
    {
        // Computed outside this code, with Python hashlib, by Dropbox's published rule: SHA-256 of
        // the joined SHA-256 values of each 4 MiB block.
        const int block = 4 * 1024 * 1024;
        foreach (var (content, expected) in new (byte[], string)[] {
            (Array.Empty<byte>(),
                "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"),
            (new byte[block], "c7e946d101855255d919ef0c70718633adf77d3dfb3adeeecf5d0cb4e951be58"),
            ([.. new byte[block], 1],
                "fdee2e9e8f42a65603723c99dcba71faf154b2c0a1379c82e98ece4816be2ee4") })
        {
            using var hash = new ContentHash();
            var first = Math.Min(1, content.Length);
            hash.Append(content.AsSpan(0, first));
            hash.Append(content.AsSpan(first));
            Check.Require(hash.TotalBytes == content.Length && hash.Finish() == expected,
                $"Wrong digest for {content.Length} bytes");
        }
        return Task.CompletedTask;
    }
}
