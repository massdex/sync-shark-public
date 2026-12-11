using System.Text.Json;

namespace SyncShark.Core.Contracts;

/// <summary>Dropbox get_thumbnail_batch limits and supported source formats (files.stone).</summary>
public static class FileThumbnail
{
    private static readonly JsonElement Contract=Load();
    private static JsonElement Load() {
        using var doc=CliCatalogResource.Load(typeof(FileThumbnail).Assembly,"SyncShark.FileThumbnails.json");
        return doc.RootElement.Clone();
    }
    public static int BatchMaximum {get;}=Contract.GetProperty("batchMaximum").GetInt32();
    public const string List="w64h64", Grid="w256h256", Detail="w1024h768";
    private static readonly HashSet<string> Extensions=Contract.GetProperty("extensions").EnumerateArray().Select(e=>e.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public static string ForView(bool grid)=>grid?Grid:List;
    public static bool CanRead(string path)=>Extensions.Contains(Path.GetExtension(path));
}
