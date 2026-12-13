using SyncShark.Core.Tests.Convergence;
using Android.Systems;
using SyncShark.Android.Storage;
using SyncShark.Core.Store;
using SyncShark.Core.Decide;
using System.Security.Cryptography;
using static SyncShark.Core.Tests.Convergence.StimulusKind;

namespace SyncShark.Android.Tests;

/// <summary>The shared row driver's native user, observer and private recovery bin on Android.</summary>
internal sealed class AndroidFixture(Context context, TimeProvider clock, string caseId, bool trace) : IDeviceFixture
{
    private readonly TestStorage disk = new(context);
    public string Root => disk.Root;
    public string At(string relative) => Path.Combine(Root, relative);
    public ILocalFiles Files => disk.Files;
    public ILocalObserver Observe(IObservedStore observed, ILog log)
    {
        var observer = new ChangeObserver(observed, SettingsParser.Load(), disk.Files);
        observer.ObservationLost += (id, reason, awaiting) => global::Android.Util.Log.Info("SyncTests", $"{caseId} pair={id}: observer lost: {reason}; awaiting move destination={awaiting}");
        return observer;
    }
    public void Seed(string root, TreeEntry entry) => Apply(root, new("", Side.Local,
        entry.Bytes == null ? CreateFolder : CreateFile, entry.Path, Bytes: entry.Bytes, Modified: entry.Modified));

    public void Apply(string root, Stimulus change)
    {
        var path = Path.Combine(At(root), change.Path);
        switch (change.Operation)
        {
            case ReplaceFileWithFolder: File.Delete(path); goto case CreateFolder;
            case CreateFolder: Directory.CreateDirectory(path); break;
            case ReplaceFolderWithFile: Directory.Delete(path, true); goto case CreateFile;
            case CreateFile:
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var file = new FileStream(path, FileMode.CreateNew)) file.Write(change.Bytes!);
                break;
            case EditKeepingSizeAndTime:
                var stamp = File.GetLastWriteTimeUtc(path);
                Check.Require(new FileInfo(path).Length == change.Bytes!.Length, path);
                File.WriteAllBytes(path, change.Bytes); File.SetLastWriteTimeUtc(path, stamp); return;
            case Edit: File.WriteAllBytes(path, change.Bytes!); break;
            case SafeSave:
                TraceReplacement(path, change, "before");
                var temp = path + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(temp, change.Bytes!); File.Move(temp, path, true); break;
            case RenameCase:
                var pair = disk.Pair(change.Pair, At(root), "", new([], []), "", "");
                Files.Move(pair, change.Path, change.Target!, Files.Read(pair, change.Path), caseOnly: true);
                return;
            case Move:
                var target = Path.Combine(At(root), change.Target!);
                if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target);
                return;
            case Delete: if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); return;
            default: throw new NotSupportedException(change.Operation.ToString());
        }
        var modified = change.Modified ?? clock.GetUtcNow();
        // Android storage cannot represent the FILETIME unset sentinel. Use an equally untrusted future stamp.
        bool unset = modified == DateTimeOffset.FromFileTime(0);
        File.SetLastWriteTimeUtc(path, (unset ? DateTimeOffset.FromUnixTimeSeconds(int.MaxValue) : modified).UtcDateTime);
        if (change.Operation == SafeSave) TraceReplacement(path, change, "after");
        if (unset) Check.Require(TimeRules.Unreliable(File.GetLastWriteTimeUtc(path), clock.GetUtcNow()), path);
    }

    private void TraceReplacement(string path, Stimulus change, string phase)
    {
        var stamp = new { change.Operation, phase, pid = Environment.ProcessId, tick = System.Diagnostics.Stopwatch.GetTimestamp(), change.Pair, path = Path.GetRelativePath(Root, path) };
        try
        {
            using var file = OpenSnapshot(path);
            var stat = UploadSource.Stamp(UploadSource.DescriptorPath(file));
            global::Android.Util.Log.Info("SyncTests", new { stamp, stat.Inode, stat.Size, stat.Modified, stat.ModifiedNs, stat.Changed, stat.ChangedNs, sha256 = Convert.ToHexString(SHA256.HashData(file)) }.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ErrnoException)
        { global::Android.Util.Log.Info("SyncTests", new { stamp, unavailable = e.GetType().Name, e.HResult }.ToString()); }
    }

    private static FileStream OpenSnapshot(string path) => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public IEnumerable<TreeEntry> Local(string root, bool inFlight = false)
    {
        var entries = new List<TreeEntry>();
        void Visit(string path)
        {
            try
            {
                if (inFlight && StageNames.IsStage(Path.GetFileName(path))) return;
                bool folder = File.GetAttributes(path).HasFlag(FileAttributes.Directory);
                if (!folder)
                {
                    using var file = OpenSnapshot(path);
                    using var bytes = new MemoryStream(); file.CopyTo(bytes);
                    var entry = new TreeEntry(Path.GetRelativePath(root, path), bytes.ToArray());
                    entries.Add(entry);
                    // The seed-zero Churn path is shared by the nested roots. Log only its final snapshots.
                    if (!inFlight && Path.GetFileName(path) == "file-624e9146")
                        global::Android.Util.Log.Info("SyncTests", new { root = Path.GetRelativePath(Root, root), entry.Path, sha256 = Convert.ToHexString(SHA256.HashData(entry.Bytes!)) }.ToString());
                }
                else if (path != root) entries.Add(new(Path.GetRelativePath(root, path), null));
                if (folder) foreach (var child in Directory.EnumerateFileSystemEntries(path)) Visit(child);
            }
            catch (FileNotFoundException) when (inFlight) { }
            catch (DirectoryNotFoundException) when (inFlight) { }
            catch (IOException e) when (inFlight && ((e.HResult & ushort.MaxValue) is 32 or 33 || e.HResult == OsConstants.Eagain))
            {
                global::Android.Util.Log.Info("SyncTests", new { snapshotBusy = Path.GetRelativePath(Root, path), sample = System.Diagnostics.Stopwatch.GetTimestamp(), pid = Environment.ProcessId, share = FileShare.ReadWrite | FileShare.Delete, e.HResult }.ToString());
                entries.Add(new(Path.GetRelativePath(root, path), [], Access: EntryAccess.Unreadable));
            }
        }
        Visit(root);
        return entries;
    }

    public long FileId(string path) { using var stat = Os.Lstat(path); return stat!.StIno; }
    public IEnumerable<string> RecoveredVersions()
    {
        var bin = Path.Combine(disk.State, ResourceNames.RootBinFolder);
        if (!Directory.Exists(bin)) yield break;
        foreach (var path in Directory.EnumerateFiles(bin, "*", SearchOption.AllDirectories))
        {
            using var file = File.OpenRead(path);
            var digest = Convert.ToHexString(SHA256.HashData(file));
            if (trace) global::Android.Util.Log.Info("SyncTests", $"{caseId}: {nameof(ILocalFiles.Recycle)} {Path.GetRelativePath(bin, path)} sha256={digest}");
            yield return digest;
        }
    }
    // The shared WindowsOnly tag excludes the only name-denial step on Android's emulated storage.
    public void DenyAddFile(string folder) => throw new NotSupportedException(nameof(DenyAddFile));
    public void Unblock(string path) => throw new NotSupportedException(nameof(Unblock));
    public void Dispose()
    {
        try {
            // The path below the bin entry distinguishes a whole-folder recycle from a separate file recycle.
            if (trace) global::Android.Util.Log.Info("SyncTests", $"{caseId}: bin files={RecoveredVersions().Count()}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { global::Android.Util.Log.Warn("SyncTests", $"{caseId}: bin unavailable: {e.GetType().Name}"); }
        finally { disk.Dispose(); }
    }
}
