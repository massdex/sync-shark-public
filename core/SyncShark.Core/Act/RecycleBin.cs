using SyncShark.Core.LocalFeed;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace SyncShark.Core.Act;

/// <summary>Runs the native IFileOperation recycle protocol on an STA thread and classifies its exact callbacks.</summary>
public static class RecycleBin
{
    private const string ShellLibrary = "shell32.dll";
    private const string FileOperationClassId = "3ad05575-8857-4850-9277-11b85bdb8e09";
    // shellapi.h FOF_* and shobjidl_core.h FOFX_RECYCLEONDELETE.
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOCONFIRMATION = 0x0010;
    private const uint FOF_NOERRORUI = 0x0400;
    private const uint FOF_SILENT = 0x0004;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;

    /// <summary>Recycles the verified leaf using its authenticated pairing's bin, or the live type for an unclassified root.</summary>
    internal static async Task<bool> RecycleAsync(LocalWrites.Target target, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash)
    {
        var volume = Path.GetPathRoot(target.Full)!;
        var removable = PathScope.EffectiveType(volume, target.LocalDriveType) == DriveType.Removable;
        var share = removable ? FileShare.Read : FileShare.Read | FileShare.Delete;
        if (LocalFacts.IsPointer(expected))
        {
            using var pointer = LocalWrites.Hold(target.Open(LocalNative.ReadAttributes | LocalNative.DeleteAccess, share), target.Full, expected);
            var (version, bytes) = CloudFiles.CfGetPlaceholderInfo(pointer); ct.ThrowIfCancellationRequested();
            if (version == null) throw new ChangedUnderneathException(target.Full);
            if (NoResidentBytes(expected, version.HasValue, bytes)) { NativeWrites.Discard(pointer); return true; }
            // Hydrate before shell recycle, then release DELETE access: it conflicts with the shell's open.
            try { CloudFiles.CfHydratePlaceholder(pointer); }
            catch (Exception e) when (!InsufficientSpaceException.IsDiskFull(e)) { throw new ItemFailedException(target.Full, TextKey.RecycleFailed, e); }
            expected = LocalNative.Facts(pointer);
            if (LocalFacts.IsPointer(expected)) throw new ItemFailedException(target.Full, TextKey.RecycleFailed, null);
        }
        uint access = LocalNative.ReadAttributes | (removable ? LocalNative.WriteAttributes | LocalNative.DeleteAccess : 0);
        using var held = LocalWrites.Hold(target.Open(access, share), target.Full, expected);
        var full = Path.GetFullPath(target.Full);
        var info = LocalNative.Info(held); ct.ThrowIfCancellationRequested();
        if (removable) return RecycleOnRemovable(full, volume, held, info.Folder, ct);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { done.SetResult(SendToShell(full, ct)); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { done.SetCanceled(ct); } catch (Exception e) { done.SetException(e); } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        try { return await done.Task.ConfigureAwait(false); }
        catch (ItemFailedException veto) when (veto.Cause == TextKey.RecycleUnavailable && !expected.IsFolder && newHash != null) {
            // The attribute handle pins identity; ReadContent verifies it and denies writers while hashing.
            string digest;
            try {
                using var source = LocalNative.ReadContent(held, full, FileShare.Read, out _, out _);
                using var hash = newHash();
                digest = await ContentDigest.Digest(source, hash, null, ct);
            } catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) {
                throw new ItemFailedException(full, veto.Cause, e); // Without proof, offer Retry only.
            }
            throw new ItemFailedException(full, veto.Cause, veto, digest);
        }
    }

    private static bool RecycleOnRemovable(string full, string volume, SafeFileHandle held, bool folder, CancellationToken ct)
    {
        using var parent = LocalNative.Open(volume, LocalNative.ReadAttributes | LocalNative.Traverse, FileShare.ReadWrite);
        var bin = Path.Combine(volume, ResourceNames.RootBinFolder); Directory.CreateDirectory(bin);
        using var target = LocalNative.Open(bin, LocalNative.ReadAttributes | LocalNative.Traverse, FileShare.ReadWrite);
        var directory = LocalNative.Info(target); if (LocalNative.IsLink(directory.Attributes)) return false;
        if (!directory.Folder) throw new ChangedUnderneathException(bin);
        File.SetCreationTimeUtc(held, DateTime.UtcNow);
        for (int ordinal = 1;; ordinal = checked(ordinal + 1)) {
            ct.ThrowIfCancellationRequested(); var name = BinName(Path.GetFileName(full), folder, ordinal);
            try { NativeWrites.Rename(held, target, name); return true; }
            catch (IOException e) when ((e.HResult & ushort.MaxValue) is 80 or LocalErrors.ErrorAlreadyExists) { }
        }
    }
    internal static bool NoResidentBytes(LocalFacts facts, bool owned, long onDisk) => LocalFacts.IsPointer(facts) && owned && onDisk == 0;

    private static bool SendToShell(string fullPath,
        CancellationToken ct)
    {
        // The shell parser rejects a full path that keeps forward slashes (E_INVALIDARG), so normalise once here.
        var shellPath = Path.GetFullPath(fullPath);
        IFileOperation? operation = null;
        var item = IntPtr.Zero;
        var sink = new DeleteSink(fullPath);
        try
        {
            operation = (IFileOperation)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid(FileOperationClassId), throwOnError: true)!)!;
            CheckResult(operation.SetOperationFlags(FOF_ALLOWUNDO | FOF_NOCONFIRMATION |
                FOF_NOERRORUI | FOF_SILENT | FOFX_RECYCLEONDELETE), fullPath);
            var iid = new Guid(IShellItem.InterfaceId);
            CheckResult(SHCreateItemFromParsingName(shellPath, IntPtr.Zero, ref iid, out item), fullPath);
            ct.ThrowIfCancellationRequested();
            CheckResult(operation.DeleteItem(item, sink), fullPath);
            ct.ThrowIfCancellationRequested();
            if (!sink.Succeeded(operation.PerformOperations())) return false;
            CheckResult(operation.GetAnyOperationsAborted(out var aborted), fullPath);
            return !aborted && sink.Received && LocalStat.Read(fullPath) == null;
        }
        finally { if (item != IntPtr.Zero) Marshal.Release(item); if (operation is not null) Marshal.FinalReleaseComObject(operation); GC.KeepAlive(sink); }
    }
    private static void CheckResult(int result, string path) { if (result < 0) throw new COMException(path, result); }
    [DllImport(ShellLibrary, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext,
        ref Guid interfaceId, out IntPtr item);
    private static string BinName(string name,bool folder,int ordinal)=>ordinal==1?name:
        (folder?name:Path.GetFileNameWithoutExtension(name))+" ("+ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture)+")"+(folder?"":Path.GetExtension(name));
    /// <summary>Trims expired entries from each removable volume’s recovery folder and reports any item failure.</summary>
    public static Task TrimAsync(IEnumerable<string> pcRoots, TimeProvider clock, CancellationToken ct, ILog? log = null)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-SettingsParser.Load().RecycleBinTrimDays); ItemFailedException? failure = null;
        foreach (var root in pcRoots.Select(x => Path.GetPathRoot(Path.GetFullPath(x))!).Distinct(StringComparer.OrdinalIgnoreCase)) {
            ct.ThrowIfCancellationRequested(); if (new DriveInfo(root).DriveType != DriveType.Removable) continue;
            var bin = Path.Combine(root, ResourceNames.RootBinFolder);
            try { using var parent = LocalNative.Open(bin, LocalNative.ReadAttributes | LocalNative.Traverse, FileShare.ReadWrite); if (!LocalNative.IsLink(LocalNative.Info(parent).Attributes)) foreach(var path in Directory.EnumerateFileSystemEntries(bin)) Trim(path,cutoff,ct,ref failure,log); }
            catch(IOException e) when(LocalErrors.Missing(e.HResult)) { }
        }
        if(failure is not null) throw failure; return Task.CompletedTask;
    }
    private static void Trim(string path,DateTime? cutoff,CancellationToken ct,ref ItemFailedException? failure,ILog? log)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var held=NativeWrites.Open(path,LocalNative.ReadAttributes|LocalNative.DeleteAccess,FileShare.ReadWrite);
            // Denying delete sharing pins this exact name while a directory is enumerated; leaves are deleted by handle.
            if(cutoff is {} threshold && File.GetCreationTimeUtc(held)>=threshold) return;
            var info=LocalNative.Info(held);
            if(info.Folder && !LocalNative.IsLink(info.Attributes))
                foreach(var child in Directory.EnumerateFileSystemEntries(path)) Trim(child,null,ct,ref failure,log);
            NativeWrites.Discard(held); log.Result(nameof(Trim),nameof(Outcome.Done),Path.GetFileName(path));
        }
        catch(IOException error) when(LocalErrors.Missing(error.HResult)) { /* Already gone. */ }
        catch(Exception error) when(error is IOException or Win32Exception or UnauthorizedAccessException or ChangedUnderneathException)
        { log.Result(nameof(Trim),error.GetType().Name,Path.GetFileName(path)); failure ??= new ItemFailedException(path,LocalErrors.Cause(error,TextKey.RecycleFailed),error); }
    }
}
