using System.Text;

namespace SyncShark.Core.Act;

/// <summary>This device's lasting ID, and the logs downloaded from other devices, which are kept only while the app runs.</summary>
public sealed class DeviceStore(string productRoot)
{
    private readonly string idFile = Path.Combine(productRoot, ResourceNames.StateFolder, ResourceNames.DeviceIdFile);
    private readonly string history = Path.GetFullPath(Path.Combine(productRoot, ResourceNames.DownloadedHistoryFolder));
    private readonly Lock gate = new();
    private string? id;

    /// <summary>This device's ID, made at the first question. A file that cannot be read throws, so that no failure turns the device into a second one.</summary>
    public string DeviceId()
    {
        lock (gate) return id ??= Saved() ?? Create();
    }

    private string? Saved()
    {
        try { return File.ReadAllText(idFile) is var text && ResourceNames.IsId(text) ? text : null; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private string Create()
    {
        var made = ResourceNames.NewId();
        Directory.CreateDirectory(Path.GetDirectoryName(idFile)!);
        using var file = new FileStream(idFile, FileMode.Create, FileAccess.Write, FileShare.None);
        file.Write(Encoding.UTF8.GetBytes(made));
        file.Flush(true); // The ID is used only once it is on the disk.
        return made;
    }

    /// <summary>The folder with the downloaded logs of one device of one account; it need not exist.</summary>
    public string Folder(string account, string device) => Child(Child(history, account), device);

    /// <summary>An empty file for a download or its unpacked lines, which goes when it is closed.</summary>
    public FileStream Stage()
    {
        Directory.CreateDirectory(history);
        return new(Path.Combine(history, ResourceNames.NewId()), new FileStreamOptions
            { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose });
    }

    /// <summary>Puts lines in place of the bytes from <paramref name="start"/> to <paramref name="end"/> of a downloaded log. With both at the end of the log
    /// they are added; with both the same elsewhere, they are inserted.
    /// A refused or cancelled change leaves the log as it was; after an <see cref="IOException"/> it can be half written, and the caller has to fetch it again.</summary>
    public async Task ReplaceAsync(string account, string device, string log, long start, long end, Stream lines, CancellationToken ct)
    {
        var folder = Folder(account, device);
        var path = Child(folder, log);
        Directory.CreateDirectory(folder);
        await using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, end);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, file.Length);
        await using var rest = Stage();
        file.Position = end;
        await file.CopyToAsync(rest, ct);
        rest.Position = 0;
        // From here on it is not cancelled: a log written by half would no longer match what the caller knows of it.
        file.Position = start;
        await lines.CopyToAsync(file, CancellationToken.None);
        await rest.CopyToAsync(file, CancellationToken.None);
        file.SetLength(file.Position);
    }

    /// <summary>Deletes the downloaded logs of one account, or of all.</summary>
    public void Clear(string? account = null)
    {
        var folder = account == null ? history : Child(history, account);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    // Only a name directly in the folder: with an empty name or "..", Clear would delete what is not the store's.
    private static string Child(string folder, string name)
    {
        var path = Path.GetFullPath(Path.Combine(folder, name));
        return Path.GetDirectoryName(path) == folder ? path : throw new ArgumentException(null, nameof(name));
    }
}
