using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

// The terminal status determines whether the listing is complete.
internal sealed class FolderChildPage(bool paged, Func<object?, Task> sendPage)
{
    private static readonly int EmptyBytes = JsonSerializer.SerializeToUtf8Bytes(new ApiResult(ApiResult.Ok, Array.Empty<FolderChild>()), ApiWire.Json).Length;
    private int bytes = EmptyBytes;
    internal List<FolderChild> Rows { get; } = [];
    internal bool Emitted { get; private set; }

    internal async ValueTask Flush()
    {
        if (!paged || Rows.Count == 0) return;
        await sendPage(Rows.ToArray());
        Emitted = true;
        Rows.Clear();
        bytes = EmptyBytes;
    }

    internal async ValueTask Add(FolderChild child)
    {
        if (paged) {
            int size = JsonSerializer.SerializeToUtf8Bytes(child, ApiWire.Json).Length;
            if (Rows.Count > 0 && bytes + ","u8.Length + size > PipeFrame.MaximumPayload) {
                await Flush();
            }
            bytes += size + (Rows.Count == 0 ? 0 : ","u8.Length);
        }
        Rows.Add(child);
    }
}
