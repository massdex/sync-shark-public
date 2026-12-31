using SyncShark.Core.LocalFeed;
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;

namespace SyncShark.Core.Act;

/// <summary>Same-volume custody of displaced versions under a verified private directory.</summary>
public static class RecycleBin
{
    internal static bool NoResidentBytes(LocalFacts facts, bool owned, long onDisk) => LocalFacts.IsPointer(facts) && owned && onDisk == 0;

    // One function: one handle holds the checked item until it is in the bin or, when the bin refuses it, until its content is hashed; so what is moved or hashed is what was checked.
    internal static async Task<(string Entry, string Path)?> RecycleAsync(HeldTarget target, LocalFacts expected,
        CancellationToken ct, Func<IContentHash>? newHash, string? fixture, ILog? log, Action<string, long>? moved, bool emptied = false)
    {
        ct.ThrowIfCancellationRequested();
        if (Prepare(target, expected, ct) is not {} prepared) return null;
        expected = prepared;
        using var held = OpenForRecycle(target, expected, newHash);
        var leaf = Path.GetFileName(IdentityPaths.FinalPath(held));
        try
        {
            var (root, folder) = Root(held, fixture);
            using var bin = Pin(root, held, create: true);
            var entry = ResourceNames.NewId();
            var directory = Path.Combine(root, entry);
            LocalWrites.CreateDirectory(directory);
            using var destination = new DirectoryChain(directory);
            ct.ThrowIfCancellationRequested();
            NativeWrites.Rename(held, destination.Last, leaf);
            // From here nothing can arrive under its old path, so this look is final: a folder that was filled meanwhile goes back as it is.
            if (emptied && Directory.EnumerateFileSystemEntries(Path.Combine(directory, leaf)).Any())
            {
                NativeWrites.Rename(held, target.Parent, leaf);
                return null;
            }
            if (!expected.IsFolder) moved?.Invoke(folder, expected.Size);
            else if (!emptied && moved != null) _ = Task.Run(() => VisitItem(directory, null, true, ct, size => moved(folder, size),
                (path, error) => log.Result(nameof(RecycleAsync), error.GetType().Name, Path.GetFileName(path))), ct);
            return (entry, leaf);
        }
        catch (Exception error) when (Failure(error) && !InsufficientSpaceException.IsDiskFull(error))
        {
            if (expected.IsFolder || newHash == null) throw new ItemFailedException(target.Full, TextKey.RecycleFailed, error);
            // Only the still-held, unchanged original can authorise the refusal action.
            LocalWrites.Check(target, expected);
            using var source = new FileStream(held, FileAccess.Read);
            using var hash = newHash();
            var digest = await ContentDigest.Digest(source, hash, null, ct);
            throw new ItemFailedException(target.Full, TextKey.RecycleUnavailable, error, digest);
        }
    }

    private static SafeFileHandle OpenForRecycle(HeldTarget target, LocalFacts expected, Func<IContentHash>? newHash)
    {
        var access = LocalNative.ReadAttributes | LocalNative.DeleteAccess;
        if (LocalFacts.IsPointer(expected)) return LocalWrites.Hold(target.Open(access, FileShare.None), target.Full, expected);
        if (!expected.IsFolder && newHash != null) access |= LocalNative.ReadData;
        SafeFileHandle opened;
        try { opened = target.Open(access, FileShare.Read); }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) && LocalErrors.Cause(e, TextKey.RecycleFailed) == TextKey.FailLocalInUse)
        { throw new ItemFailedException(target.Full, TextKey.RecycleFailed, e); }
        return LocalWrites.Hold(opened, target.Full, expected);
    }

    private static LocalFacts? Prepare(HeldTarget target, LocalFacts expected, CancellationToken ct)
    {
        if (LocalFacts.IsPointer(expected))
        {
            // Shared with nobody: a pointer another program reads would keep its name and lose its pin, and nothing could be installed there.
            using var pointer = OpenForRecycle(target, expected, null);
            var (version, bytes) = CloudFiles.CfGetPlaceholderInfo(pointer);
            ct.ThrowIfCancellationRequested();
            if (version == null) throw new ChangedUnderneathException(target.Full);
            if (NoResidentBytes(expected, version.HasValue, bytes))
            {
                NativeWrites.Discard(pointer);
                return null;
            }
            // A partially resident file is not a saved copy until hydration completes.
            try { CloudFiles.CfHydratePlaceholder(pointer); }
            catch (Exception e) when (!InsufficientSpaceException.IsDiskFull(e)) { throw new ItemFailedException(target.Full, TextKey.RecycleFailed, e); }
            expected = LocalNative.Facts(pointer);
            if (LocalFacts.IsPointer(expected)) throw new ItemFailedException(target.Full, TextKey.RecycleFailed, null);
        }
        return expected;
    }

    // One function: the bin, the parents and the copy stay held from the first look until its bytes are proven; only then does the caller get the handle.
    internal static async Task<(FileStream File, string Folder)?> Verified(SafeFileHandle target, string? fixture, (string Entry, string Path) copy,
        RemoteFacts? source, Func<IContentHash>? newHash, CancellationToken ct)
    {
        if (copy.Entry.Length != ResourceNames.IdLength || !Guid.TryParseExact(copy.Entry, ResourceNames.IdFormat, out _) || !WindowsNames.IsWindowsTransferPath(copy.Path)) return null;
        SafeFileHandle? handle = null;
        FileStream? file = null;
        try
        {
            var (root, folder) = Root(target, fixture);
            using var bin = Pin(root, target, create: false);
            var entry = Path.Combine(root, copy.Entry);
            // Observation composes Unicode; the retained tree keeps the device spelling.
            var relative = copy.Path;
            if (!System.Text.Ascii.IsValid(relative) && LocalStat.Read(Path.Combine(entry, relative)) == null)
            {
                if (PathNames.Resolve(entry, relative, LocalStat.Read, LocalStat.CheckAlternate) is not { Facts: not null } found) return null;
                relative = found.Path;
            }
            var path = Path.Combine(entry, relative);
            using var parents = new DirectoryChain(Path.GetDirectoryName(path)!, (parent, name) => {
                var directory = LocalNative.Facts(parent);
                if (!directory.IsFolder || directory.Size < 0) throw new InvalidDataException(name);
            });
            handle = NativeWrites.Open(path, LocalNative.ReadData | LocalNative.WriteAttributes | LocalNative.DeleteAccess, FileShare.Read);
            var info = LocalNative.Info(handle);
            if (info.Folder || source != null && info.Size != source.Size || LocalFacts.IsOnlineOnlyAttributes(info.Attributes) ||
                LocalNative.Facts(handle, info).Size < 0 || info.Identity.VolumeSerialNumber != LocalNative.Info(target).Identity.VolumeSerialNumber) return null;
            file = new FileStream(handle, FileAccess.Read);
            using var hash = source == null ? null : newHash!();
            if (hash != null && !await ContentDigest.Matches(file, hash, source!.Hash, ct)) return null;
            handle = null;
            return (file, folder);
        }
        catch (Exception error) when (Failure(error)) { return null; } // No installation has started.
        finally
        {
            if (handle != null)
            {
                file?.Dispose();
                handle.Dispose();
            }
        }
    }

    private static bool Failure(Exception e) => LocalErrors.IsFileFailure(e) || e is InvalidDataException or ChangedUnderneathException;

    /// <summary>The bin on the volume of what is held: the path that every access takes, and its folder as the user finds it in Explorer.</summary>
    internal static (string Path, string Folder) Root(SafeFileHandle held, string? fixture)
    {
        if (fixture != null) return (fixture, fixture);
        var homePath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        using var home = LocalNative.Open(homePath, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
        if (LocalNative.Info(held).Identity.VolumeSerialNumber == LocalNative.Info(home).Identity.VolumeSerialNumber)
        {
            var own = ResourceNames.RecoveryRoot(homePath);
            return (own, own);
        }
        var volume = VolumeRoot(held);
        var name = ResourceNames.VolumeBinPrefix + DriveImages.User.Value;
        return (Path.Combine(volume, name), Path.Combine(ShownVolume(held) ?? volume, name));
    }

    /// <summary>The drive, or the folder it is mounted in, that shows the volume of what is held; null when nothing shows it.</summary>
    internal static string? ShownVolume(SafeFileHandle held)
    {
        var inner = IdentityPaths.FinalPath(held, volumeGuid: true);
        var below = inner[Path.GetPathRoot(inner)!.Length..];
        try { return IdentityPaths.FinalPath(held) is var shown && shown.EndsWith(below, StringComparison.Ordinal) ? shown[..^below.Length] : null; }
        catch (IOException) { return null; }
    }

    private static string VolumeRoot(SafeFileHandle held) => Path.GetPathRoot(IdentityPaths.FinalPath(held, volumeGuid: true))!;

    private static readonly Lock room = new();

    /// <summary>Makes room for this many bytes on the volume of a held folder; false when even the whole bin there would not be enough.</summary>
    internal static bool MakeRoom(HeldTarget target, string? fixture, long bytes, Func<(long Blocks, long BlockBytes)>? free,
        CancellationToken ct, ILog? log, Action<string, long>? moved, LocalFacts? expected = null, Func<IContentHash>? newHash = null)
    {
        var folder = target.Parent;
        var volume = VolumeRoot(folder);
        free ??= () => NativeWrites.FreeSpace(volume);
        if (BinRoom.Fits(free(), bytes)) return true;
        // One at a time, so that two downloads do not each delete for the room that one of them already made.
        lock (room)
        {
            // Do not spend older versions on a replacement already blocked by another open file.
            if (expected is { IsFolder: false }) OpenForRecycle(target, expected, newHash).Dispose();
            DirectoryChain? pin = null;
            var shown = string.Empty;
            try { return BinRoom.Make(bytes, free, OldestFirst, Released, Delete, ct); }
            catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return false; } // No private bin yet.
            catch (Exception e) when (Failure(e))
            {
                Report(volume, e);
                return false;
            }
            finally { pin?.Dispose(); }

            IReadOnlyList<string> OldestFirst()
            {
                (var bin, shown) = Root(folder, fixture);
                pin = Pin(bin, folder, create: false);
                return [.. Entries(bin).Where(entry => Holds(entry, ct, Report)).OrderBy(Directory.GetLastWriteTimeUtc)];
            }
            void Delete(string entry)
            {
                if (!VisitItem(entry, null, false, ct, size => moved?.Invoke(shown, size), Report)) log.Result(nameof(MakeRoom), nameof(Outcome.Done), Path.GetFileName(entry));
            }
        }

        long Released(string entry)
        {
            long bytes = 0;
            VisitItem(entry, null, true, ct, size => bytes = checked(bytes + size), Report, released: true);
            return bytes;
        }
        void Report(string path, Exception error) => log.Result(nameof(MakeRoom), error.GetType().Name, Path.GetFileName(path));
    }

    private static DirectoryChain Pin(string path, SafeFileHandle volume, bool create)
    {
        var directory = new DirectoryInfo(path);
        var acl = DriveImages.PrivateAccess();
        if (create)
        {
            using var parent = new DirectoryChain(directory.Parent!.FullName);
            directory.Create(acl);
        }
        var pin = new DirectoryChain(path);
        try
        {
            const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
            if (directory.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) != acl.GetSecurityDescriptorSddlForm(sections) ||
                LocalNative.Info(pin.Last).Identity.VolumeSerialNumber != LocalNative.Info(volume).Identity.VolumeSerialNumber)
                throw new UnauthorizedAccessException(path);
            return pin;
        }
        catch
        {
            pin.Dispose();
            throw;
        }
    }

    private static IEnumerable<string> Entries(string bin) => Directory.EnumerateDirectories(bin).Where(entry =>
        Path.GetFileName(entry) is { Length: ResourceNames.IdLength } name && Guid.TryParseExact(name, ResourceNames.IdFormat, out _));

    // An entry is one fresh folder and one rename into it, so a folder that holds something is complete and an empty one may still be filled.
    private static bool Holds(string entry, CancellationToken ct, Action<string, Exception> report)
    {
        ct.ThrowIfCancellationRequested();
        try { return Directory.EnumerateFileSystemEntries(entry).Any(); }
        catch (Exception e) when (Failure(e))
        {
            report(entry, e);
            return false;
        }
    }

    /// <summary>The folders of the bins in reach, also of one that is empty or cannot be read: first the one on the drive of the user's local application data. No entry is read.</summary>
    internal static IReadOnlyList<string> Folders(IEnumerable<string> roots, string? fixture, CancellationToken ct, ILog? log)
    {
        var found = new List<string>();
        Bins(roots, fixture, null, ct, (folder, _) =>
        {
            if (Directory.Exists(folder)) found.Add(folder);
        }, (path, error) => log.Result(nameof(Folders), error.GetType().Name, Path.GetFileName(path)));
        var own = ResourceNames.RecoveryRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        return [.. found.OrderBy(folder => folder != own).ThenBy(folder => folder, StringComparer.OrdinalIgnoreCase)];
    }

    internal static IReadOnlySet<string> List(IEnumerable<string> roots, string? fixture, string? only, CancellationToken ct, ILog? log)
    {
        var listed = new HashSet<string>();
        Bins(roots, fixture, only, ct, (_, entries) => listed.UnionWith(entries.Where(entry => Holds(entry, ct, Report)).Select(entry => Path.GetFileName(entry))), Report);
        return listed;

        void Report(string path, Exception error) => log.Result(nameof(List), error.GetType().Name, Path.GetFileName(path));
    }

    // Given a list, removes only its entries and returns those it removed; otherwise returns the entries still present, and none when it measures.
    internal static (long Bytes, IReadOnlySet<string> Entries) Visit(IEnumerable<string> roots, string? fixture, string? only,
        DateTime? cutoff, bool measure, CancellationToken ct, ILog? log, Action<string, long>? moved, IReadOnlySet<string>? listed = null)
    {
        var entries = new HashSet<string>();
        long bytes = default;
        if (measure) moved = (_, size) => bytes = checked(bytes + size);
        ItemFailedException? failure = null;
        Bins(roots, fixture, only, ct, (folder, found) =>
        {
            foreach (var path in found)
            {
                var name = Path.GetFileName(path);
                if (listed?.Contains(name) == false) continue;
                if (VisitItem(path, cutoff, measure, ct, size => moved?.Invoke(folder, size), Report) == (listed == null) && !measure) entries.Add(name);
            }
        }, Report);
        if (failure != null) throw failure;
        return (bytes, entries);

        void Report(string path, Exception error)
        {
            log.Result(nameof(Visit), error.GetType().Name, Path.GetFileName(path));
            failure ??= new ItemFailedException(path, LocalErrors.Cause(error, TextKey.RecycleFailed), error);
        }
    }

    /// <summary>Measures from the newest entry of all bins in reach until this many bytes are reached, then deletes every older one, the oldest first. Returns the names of those that are gone.</summary>
    internal static IReadOnlySet<string> Limit(IEnumerable<string> roots, string? fixture, long limit, CancellationToken ct, ILog? log, Action<string, long>? moved)
    {
        var gone = new HashSet<string>();
        var found = new List<(string Path, DateTime Time, string Folder)>();
        Bins(roots, fixture, null, ct, (folder, entries) =>
            found.AddRange(entries.Where(entry => Holds(entry, ct, Report)).Select(entry => (entry, Directory.GetLastWriteTimeUtc(entry), folder))), Report);
        long bytes = 0;
        var crossing = DateTime.MinValue; // Nothing is older, so nothing goes while the limit is not reached.
        foreach (var (path, time, _) in found.OrderByDescending(entry => entry.Time))
        {
            VisitItem(path, null, true, ct, size => bytes = checked(bytes + size), Report);
            if (bytes < limit) continue;
            crossing = time;
            break;
        }
        foreach (var (path, _, folder) in found.Where(entry => entry.Time < crossing).OrderBy(entry => entry.Time))
        {
            try
            {
                var bin = Path.GetDirectoryName(path)!;
                using var volume = LocalNative.Open(bin, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
                using var pin = Pin(bin, volume, create: false);
                // A half deleted entry would send MakeRoom on to a newer one, so a full disk waits for this one at most.
                lock (room)
                    if (VisitItem(path, null, false, ct, size => moved?.Invoke(folder, size), Report)) continue;
                gone.Add(Path.GetFileName(path));
                log.Result(nameof(Limit), nameof(Outcome.Done), Path.GetFileName(path));
            }
            catch (Exception e) when (Failure(e)) { Report(path, e); }
        }
        return gone;

        void Report(string path, Exception error) => log.Result(nameof(Limit), error.GetType().Name, Path.GetFileName(path));
    }

    // Visits the bin of each volume, or only the one with this folder. It is opened, checked and held only while its entries are read.
    private static void Bins(IEnumerable<string> roots, string? fixture, string? only, CancellationToken ct,
        Action<string, IEnumerable<string>> visit, Action<string, Exception> report)
    {
        var volumes = new HashSet<ulong>();
        IEnumerable<string> paths = fixture != null ? [Path.GetDirectoryName(fixture)!] : roots.Prepend(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            .Concat(DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.Name));
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            string? folder = null;
            try
            {
                using var volume = LocalNative.Open(path, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
                if (!volumes.Add(LocalNative.Info(volume).Identity.VolumeSerialNumber)) continue;
                (var bin, folder) = Root(volume, fixture);
                if (only == null || only.Equals(folder, StringComparison.OrdinalIgnoreCase)) visit(folder, Held(bin, volume));
            }
            catch (IOException e) when (LocalErrors.Missing(e.HResult)) { } // No private bin yet.
            catch (Exception e) when (Failure(e))
            {
                if (only == null || folder != null) report(path, e); // What fails before its folder is known is another bin's.
            }
        }

        static IEnumerable<string> Held(string bin, SafeFileHandle volume)
        {
            using var pin = Pin(bin, volume, create: false);
            foreach (var entry in Entries(bin)) yield return entry;
        }
    }

    // Tells the size of each file: what is there when it measures, and what is gone, as a negative number, when it deletes.
    private static bool VisitItem(string path, DateTime? expiry, bool measure, CancellationToken ct,
        Action<long>? tell, Action<string, Exception> report, bool released = false)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            // What gives room is opened as for its deletion, so what refuses that does not count, nor does a file that anyone else has open.
            using var held = NativeWrites.Open(path, LocalNative.ReadAttributes | (measure && !released ? 0 : LocalNative.DeleteAccess), released && File.Exists(path) ? FileShare.None : FileShare.ReadWrite);
            var info = LocalNative.Info(held);
            if (expiry is {} limit && info.Modified.UtcDateTime >= limit) return true;
            var link = (info.Folder || !measure && info.Attributes.HasFlag(FileAttributes.ReadOnly)) && LocalNative.IsReparsePoint(info.Attributes) && LocalNative.Facts(held, info).Size < 0;
            if (info.Folder && !link)
                foreach (var child in Directory.EnumerateFileSystemEntries(path)) VisitItem(child, null, measure, ct, tell, report, released);
            if (!measure) NativeWrites.Discard(held, !link && info.Attributes.HasFlag(FileAttributes.ReadOnly)); // A read-only link refuses, and stays.
            if (!info.Folder) tell?.Invoke(!measure ? -info.Size : released ? NativeWrites.Released(held, info) : info.Size);
            return measure;
        }
        catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return !measure && expiry == null; } // Emptying did not remove it.
        catch (Exception e) when (Failure(e))
        {
            report(path, e);
            return true;
        }
    }
}
