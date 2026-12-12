#if WINDOWS
using System.Text.Json;
using SyncShark.Core.Contracts;
using System.Text.Json.Serialization;
namespace SyncShark.Core.Act;

/// <summary>The marker is a sibling of the body directory. No pathname in the marker is used to open a file.</summary>
public static partial class DriveImages
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record FailedImage([property:JsonPropertyName("account")] string Account,
        [property:JsonPropertyName("path")] string Path,[property:JsonPropertyName("reason")] string Reason);
    private const string Marker="failed.json";
    /// <summary>Publish the reason beside the retained body without replacing another generation.</summary>
    public static void KeepFailedSave(FailedSaveRow save) {
        var body=System.IO.Path.GetDirectoryName(save.LocalPath)!;
        using var held=new SelectedFiles.DirectoryChain(body);
        if(System.IO.Path.GetFileName(body)!=DriveImages.Body) throw new InvalidDataException();
        var generation=Directory.GetParent(body)!.FullName;
        var temp=System.IO.Path.Combine(generation,ResourceNames.NewId());
        using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            JsonSerializer.Serialize(file,new FailedImage(save.Account,save.Path,save.Reason)); file.Flush(true);
        }
        File.Move(temp,System.IO.Path.Combine(generation,Marker));
    }
    /// <summary>List retained versions from complete markers and their ordinary sibling images.</summary>
    public static FailedSaveRow[] ReadFailedSaves(string root) {
        var rows=new List<FailedSaveRow>();
        Walk(root,run=>Walk(run,generation=>{
            var body=System.IO.Path.Combine(generation,DriveImages.Body);
            using var pinned=new SelectedFiles.DirectoryChain(body);
            var marker=System.IO.Path.Combine(generation,Marker);
            using var stream=SelectedFiles.OpenFile(marker);
            if(JsonSerializer.Deserialize<FailedImage>(stream) is not {Account.Length:>0,Path.Length:>0,Reason:not null} meta) return;
            const int firstAmbiguousCount=2; // A body contains exactly one image.
            var names=Directory.EnumerateFileSystemEntries(body).Take(firstAmbiguousCount).ToArray();
            if(names is not [var name]) return;
            using var image=SelectedFiles.OpenFile(name);
            rows.Add(new(meta.Account,meta.Path,meta.Reason,name));
        }));
        return rows.ToArray();
    }
    private static void Walk(string path,Action<string> child) {
        try {
            using var held=new SelectedFiles.DirectoryChain(path);
            foreach(var dir in Directory.EnumerateDirectories(path)) {
                if(!Guid.TryParseExact(System.IO.Path.GetFileName(dir),ResourceNames.IdFormat,out _)) continue;
                try { using var next=new SelectedFiles.DirectoryChain(dir); child(dir); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { /* Keep incomplete images; read the next generation. */ }
            }
        } catch(Exception e) when(e is DirectoryNotFoundException or FileNotFoundException || e is IOException && !Directory.Exists(path)) { }
    }
}
#endif
