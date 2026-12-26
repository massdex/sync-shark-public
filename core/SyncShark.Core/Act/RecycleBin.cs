using SyncShark.Core.LocalFeed;
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;

namespace SyncShark.Core.Act;

/// <summary>Same-volume custody of displaced versions under a verified private directory.</summary>
public static class RecycleBin
{
    internal static bool NoResidentBytes(LocalFacts facts, bool owned, long onDisk) => LocalFacts.IsPointer(facts) && owned && onDisk == 0;

    internal static async Task<(string Entry, string Path)?> RecycleAsync(LocalWrites.Target target, LocalFacts expected,
        CancellationToken ct, Func<IContentHash>? newHash, string? fixture)
    {
        ct.ThrowIfCancellationRequested();
        if (Prepare(target, expected, ct) is not {} prepared) return null;
        expected = prepared;
        var access = LocalNative.ReadAttributes | LocalNative.DeleteAccess;
        if (!expected.IsFolder && newHash != null) access |= LocalNative.ReadData;
        SafeFileHandle opened;
        try { opened = target.Open(access, FileShare.Read); }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) && LocalErrors.Cause(e, TextKey.RecycleFailed) == TextKey.FailLocalInUse)
        { throw new ItemFailedException(target.Full, TextKey.RecycleFailed, e); }
        using var held = LocalWrites.Hold(opened, target.Full, expected);
        var leaf = Path.GetFileName(LocalNative.FinalPath(held));
        try
        {
            var root = Root(held, fixture);
            using var bin = Pin(root, held, create: true);
            var entry = ResourceNames.NewId();
            var directory = Path.Combine(root, entry);
            LocalWrites.CreateDirectory(directory);
            using var destination = new SelectedFiles.DirectoryChain(directory);
            ct.ThrowIfCancellationRequested();
            NativeWrites.Rename(held, destination.Last, leaf);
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

    private static LocalFacts? Prepare(LocalWrites.Target target, LocalFacts expected, CancellationToken ct)
    {
        if (LocalFacts.IsPointer(expected))
        {
            using var pointer = LocalWrites.Hold(target.Open(LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.Read), target.Full, expected);
            var (version, bytes) = CloudFiles.CfGetPlaceholderInfo(pointer); ct.ThrowIfCancellationRequested();
            if (version == null) throw new ChangedUnderneathException(target.Full);
            if (NoResidentBytes(expected, version.HasValue, bytes)) { NativeWrites.Discard(pointer); return null; }
            // A partially resident file is not a saved copy until hydration completes.
            try { CloudFiles.CfHydratePlaceholder(pointer); }
            catch (Exception e) when (!InsufficientSpaceException.IsDiskFull(e)) { throw new ItemFailedException(target.Full, TextKey.RecycleFailed, e); }
            expected = LocalNative.Facts(pointer);
            if (LocalFacts.IsPointer(expected)) throw new ItemFailedException(target.Full, TextKey.RecycleFailed, null);
        }
        return expected;
    }

    internal static async Task<FileStream?> Verified(SafeFileHandle target, string? fixture, (string Entry, string Path) copy,
        RemoteFacts source, Func<IContentHash> newHash, CancellationToken ct)
    {
        if (copy.Entry.Length != ResourceNames.IdLength || !Guid.TryParseExact(copy.Entry, ResourceNames.IdFormat, out _) || !PathNames.IsWindowsTransferPath(copy.Path)) return null;
        SafeFileHandle? handle = null;
        FileStream? file = null;
        try
        {
            var root = Root(target, fixture);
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
            using var parents = new SelectedFiles.DirectoryChain(Path.GetDirectoryName(path)!, (parent, name) => {
                var directory = LocalNative.Facts(parent);
                if (!directory.IsFolder || directory.Size < 0) throw new InvalidDataException(name);
            });
            handle = NativeWrites.Open(path, LocalNative.ReadData | LocalNative.WriteAttributes | LocalNative.DeleteAccess, FileShare.Read);
            var info = LocalNative.Info(handle);
            if (info.Folder || info.Size != source.Size || LocalFacts.IsOnlineOnlyAttributes(info.Attributes) ||
                LocalNative.Facts(handle, info).Size < 0 || info.Identity.VolumeSerialNumber != LocalNative.Info(target).Identity.VolumeSerialNumber) return null;
            file = new FileStream(handle, FileAccess.Read);
            using var hash = newHash();
            if (!StringComparer.OrdinalIgnoreCase.Equals(await ContentDigest.Digest(file, hash, null, ct), source.Hash)) return null;
            handle = null;
            return file;
        }
        catch (Exception error) when (Failure(error)) { return null; } // No installation has started.
        finally { if (handle != null) { file?.Dispose(); handle.Dispose(); } }
    }

    private static bool Failure(Exception e) => LocalErrors.IsFileFailure(e) || e is InvalidDataException or ChangedUnderneathException;

    private static string Root(SafeFileHandle held, string? fixture)
    {
        if (fixture != null) return fixture;
        var homePath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        using var home = LocalNative.Open(homePath, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
        return LocalNative.Info(held).Identity.VolumeSerialNumber == LocalNative.Info(home).Identity.VolumeSerialNumber
            ? ResourceNames.RecoveryRoot(homePath) : Path.Combine(Path.GetPathRoot(IdentityPaths.FinalPath(held, volumeGuid: true))!, ResourceNames.VolumeBinPrefix + DriveImages.User.Value);
    }

    private static SelectedFiles.DirectoryChain Pin(string path, SafeFileHandle volume, bool create)
    {
        var directory = new DirectoryInfo(path);
        var acl = DriveImages.PrivateAccess();
        if (create)
        {
            using var parent = new SelectedFiles.DirectoryChain(directory.Parent!.FullName);
            directory.Create(acl);
        }
        var pin = new SelectedFiles.DirectoryChain(path);
        try
        {
            const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
            if (directory.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) != acl.GetSecurityDescriptorSddlForm(sections) ||
                LocalNative.Info(pin.Last).Identity.VolumeSerialNumber != LocalNative.Info(volume).Identity.VolumeSerialNumber)
                throw new UnauthorizedAccessException(path);
            return pin;
        }
        catch { pin.Dispose(); throw; }
    }

    // Only a startup trim visits the legacy removable-drive folder. Never empty a public folder.
    internal static (long Bytes, IReadOnlySet<string> Entries) Visit(IEnumerable<string> roots, string? fixture,
        DateTime? cutoff, bool measure, CancellationToken ct, ILog? log)
    {
        var retained = new HashSet<string>();
        long bytes = default;
        ItemFailedException? failure = null;
        bool VisitEntry(string path, DateTime? expiry, bool legacy) => VisitItem(path, expiry, legacy, measure, ct, ref bytes, Report);
        Bins(roots, fixture, cutoff, ct, retained, VisitEntry, Report);
        if (cutoff != null) TrimLegacy(roots, cutoff.Value, VisitEntry, Report);
        if (failure != null) throw failure;
        return (bytes, retained);

        void Report(string path, Exception error)
        {
            log.Result(nameof(Visit), error.GetType().Name, Path.GetFileName(path));
            failure ??= new ItemFailedException(path, LocalErrors.Cause(error, TextKey.RecycleFailed), error);
        }
    }

    private static void Bins(IEnumerable<string> roots, string? fixture, DateTime? cutoff, CancellationToken ct,
        HashSet<string> retained, Func<string, DateTime?, bool, bool> visit, Action<string, Exception> report)
    {
        var volumes = new HashSet<ulong>();
        IEnumerable<string> paths = fixture != null ? [Path.GetDirectoryName(fixture)!] : roots.Prepend(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            .Concat(DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.Name));
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var volume = LocalNative.Open(path, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
                if (!volumes.Add(LocalNative.Info(volume).Identity.VolumeSerialNumber)) continue;
                var bin = Root(volume, fixture);
                using var pin = Pin(bin, volume, create: false);
                foreach (var entry in Directory.EnumerateDirectories(bin))
                {
                    var name = Path.GetFileName(entry);
                    if (name.Length != ResourceNames.IdLength || !Guid.TryParseExact(name, ResourceNames.IdFormat, out _)) continue;
                    if (visit(entry, cutoff, false)) retained.Add(name);
                }
            }
            catch (IOException e) when (LocalErrors.Missing(e.HResult)) { } // No private bin yet.
            catch (Exception e) when (Failure(e)) { report(path, e); }
        }
    }

    private static void TrimLegacy(IEnumerable<string> roots, DateTime cutoff, Func<string, DateTime?, bool, bool> visit, Action<string, Exception> report)
    {
        foreach (var volume in roots.Select(x => Path.GetPathRoot(Path.GetFullPath(x))!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (new DriveInfo(volume).DriveType != DriveType.Removable) continue;
            var bin = Path.Combine(volume, ResourceNames.RootBinFolder);
            try
            {
                using var pin = new SelectedFiles.DirectoryChain(bin);
                foreach (var item in Directory.EnumerateFileSystemEntries(bin)) visit(item, cutoff, true);
            }
            catch (IOException e) when (LocalErrors.Missing(e.HResult)) { }
            catch (Exception e) when (Failure(e)) { report(bin, e); }
        }
    }

    private static bool VisitItem(string path, DateTime? expiry, bool legacy, bool measure, CancellationToken ct,
        ref long bytes, Action<string, Exception> report)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var held = NativeWrites.Open(path, LocalNative.ReadAttributes | (measure ? 0 : LocalNative.DeleteAccess), FileShare.ReadWrite);
            var info = LocalNative.Info(held);
            if (expiry is {} limit && (legacy ? File.GetCreationTimeUtc(held) : info.Modified.UtcDateTime) >= limit) return true;
            if (info.Folder && (!LocalNative.IsLink(info.Attributes) || !legacy && LocalNative.Facts(held, info).Size >= 0))
                foreach (var child in Directory.EnumerateFileSystemEntries(path)) VisitItem(child, null, legacy, measure, ct, ref bytes, report);
            else if (measure && !info.Folder) bytes = checked(bytes + info.Size);
            if (!measure) NativeWrites.Discard(held);
            return measure;
        }
        catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return false; }
        catch (Exception e) when (Failure(e)) { report(path, e); return true; }
    }
}
