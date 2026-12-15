using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

/// <summary>Owns disposable shared and private directories and binds Android adapters to them.</summary>
internal sealed class TestStorage(Context context, string? key = null) : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateDirectory(Path.Combine(context.GetExternalFilesDir(null)!.AbsolutePath, key ?? Guid.NewGuid().ToString("N")));
    private readonly DirectoryInfo state = Directory.CreateDirectory(Path.Combine(context.NoBackupFilesDir!.AbsolutePath, key ?? Guid.NewGuid().ToString("N")));
    internal string Root => root.FullName;
    internal string State => state.FullName;
    private LocalWrites? files;
    internal LocalWrites Files => files ??= new(new BinContext(context, State), SettingsParser.Load());
    internal sealed class BinContext(Context parent, string path) : ContextWrapper(parent)
    {
        public override Java.IO.File NoBackupFilesDir => new(path);
    }
    internal PairDef Pair(string id, string path, string remote, PairRules rules, string remoteId, string ns)
    {
        var (volume, inode, _) = Files.RootIdentity(path);
        return new(id, id, path, remote, "dropbox", id, rules, new(volume, inode, remoteId, ns), null);
    }

    internal static async Task CheckLocalReads(Context context)
    {
        using var disk = new TestStorage(context);
        ILocalFiles files = disk.Files;
        var choice = Path.Combine(disk.State, "choice");
        Check.Require(files.RootExists(disk.Root) && !files.RootExists(choice), "Expected only the existing root");
        var cancelled = new CancellationToken(canceled: true);
        Check.Require(await files.ReadDesktopFixNamesAsync(choice, cancelled) is null, "Missing choice was not absent");

        await File.WriteAllTextAsync(choice, bool.TrueString);
        Check.Require(!files.RootExists(choice), "A file is not a root");
        Check.Require(await files.ReadDesktopFixNamesAsync(choice, default) == bool.TrueString, "Wrong stored choice");
        try
        {
            await files.ReadDesktopFixNamesAsync(choice, cancelled);
            throw new InvalidDataException("Read ignored cancellation");
        }
        catch (OperationCanceledException e) when (e.CancellationToken == cancelled) { }
    }

    public void Dispose()
    {
        root.Delete(true);
        state.Delete(true);
    }
}
