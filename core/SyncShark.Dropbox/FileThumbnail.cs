using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Dropbox get_thumbnail_batch sizes and supported source formats (files.stone).</summary>
public static class FileThumbnail
{
    private static readonly JsonElement Contract=Load();
    private static JsonElement Load() {
        using var doc=EmbeddedJson.Load(typeof(FileThumbnail).Assembly,ResourceNames.FileThumbnails);
        return doc.RootElement.Clone();
    }
    /// <summary>The sizes the list and the grid ask for.</summary>
    public const string List="w64h64", Grid="w256h256";
    private static readonly HashSet<string> Extensions=Contract.GetProperty("extensions").EnumerateArray().Select(e=>e.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    /// <summary>Whether Dropbox makes a thumbnail for this extension and has the item under this path.</summary>
    public static bool CanRead(string path)=>Extensions.Contains(Path.GetExtension(path)) && !RelativePaths.IsRespelled(path);
}
