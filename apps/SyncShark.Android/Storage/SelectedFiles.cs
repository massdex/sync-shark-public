using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Database;
using Android.OS;
using Android.Provider;
using Microsoft.Win32.SafeHandles;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
using SyncShark.Host;
using Uri = Android.Net.Uri;

namespace SyncShark.Android.Storage;

/// <summary>The files and folders the user picked, outside any pair: by path on the phone's shared storage, or by the address that Android's own window
/// gives for a file. It also owns the app's private copies of single files in its cache.</summary>
internal static class SelectedFiles
{
    private const string AddressStart = ContentResolver.SchemeContent + "://";
    private const string ReadMode = "r"; // ParcelFileDescriptor.parseMode

    /// <summary>An address stays as it is, because its app knows the file only by it.</summary>
    internal static string? Source(string given) => IsAddress(given) ? given : Path.IsPathFullyQualified(given) ? PathNames.NormalizeLocalPath(given) : null;

    private static bool IsAddress(string source) => source.StartsWith(AddressStart, StringComparison.Ordinal);

    /// <summary>The item with its facts now; the file is opened, and checked against them, only when it is read.</summary>
    internal static async Task<(LocalFacts Facts, LocalReadStream? Body)?> Read(string path, CancellationToken ct)
    {
        if (IsAddress(path)) return await ReadAddress(path, ct);
        if (LocalInventory.Read(path) is not { } facts) return null;
        return (facts, facts is { IsFolder: false, Size: >= 0 } ? new LocalReadStream(() => UploadSource.Open(path, facts, () => { }), facts.Size) : null);
    }

    /// <summary>What the app that serves the file says about it. The name is the file's name in Dropbox and in every message; the address, which can end in
    /// a number, is neither shown nor logged. Size and time of writing (milliseconds since the Unix epoch) are null when the app does not state them.</summary>
    internal static (string Name, long? Size, long? Modified) Describe(string address, CancellationToken ct = default) =>
        Ask<(string Name, long? Size, long? Modified)>(address, "", (apps, uri, stop) =>
        {
            using var row = apps.Query(uri,
                [IOpenableColumns.DisplayName, IOpenableColumns.Size, DocumentsContract.Document.ColumnLastModified], null, null, null, stop);
            if (row?.MoveToFirst() != true) throw new FileNotFoundException();
            var name = Stated(row, IOpenableColumns.DisplayName) is { } named ? row.GetString(named) : null;
            if (!PathNames.IsSingleSegment(name)) throw new ArgumentException(Text.Get(TextKey.UnsafePathSegment));
            return (name!, Stated(row, IOpenableColumns.Size) is { } size ? row.GetLong(size) : null,
                Stated(row, DocumentsContract.Document.ColumnLastModified) is { } modified ? row.GetLong(modified) : null);
        }, ct);

    // An app may leave out a column that it does not know, or give it no value.
    private static int? Stated(ICursor row, string column) => row.GetColumnIndex(column) is >= 0 and var index && !row.IsNull(index) ? index : null;

    // A file on disk is read where it is. Anything else, such as a pipe, can be read only once or does not show a change, but an upload needs the exact
    // size first and may read a part again: it is copied into the app's cache. The upload closes the copy when it is done with it, which deletes it.
    // One function: both ways of reading start from the one opened source, which is closed on every way out, as the copy is after a failure.
    private static async Task<(LocalFacts Facts, LocalReadStream? Body)?> ReadAddress(string address, CancellationToken ct)
    {
        var (name, size, modified) = Describe(address, ct);
        var given = Open(address, name, ct);
        FileStream? copy = null;
        try
        {
            using var file = Contents(given);
            if (given.StatSize >= 0) // Android gives -1 for anything but a file.
            {
                var version = StatxMetadata.Stamp(file.SafeFileHandle, name);
                // A file that its app only imitates (StorageManager.openProxyFileDescriptor) has no time of change, and a new number at each opening.
                if (version.Changed != 0)
                {
                    UploadSource.ReadOneByte(file.SafeFileHandle);
                    version = StatxMetadata.Stamp(file.SafeFileHandle, name);
                    if (size is >= 0 && size != version.Size) throw new IOException();
                    return (new LocalFacts(false, version.Inode, version.Size, LocalInventory.MtimeTicks(version.Modified, version.ModifiedNs)), new LocalReadStream(() =>
                    {
                        var again = Open(address, name, default); // The stream would pass a cancel on as a failed read.
                        try { return UploadSource.Open(Contents(again), name, version); }
                        finally { again.Close(); }
                    }, version.Size));
                }
            }
            copy = CacheCopy(FileShare.None, FileOptions.None);
            await file.CopyToAsync(copy, ct).WaitAsync(ct); // A read from a pipe that hangs cannot be cancelled; the user does not wait for it.
            given.CheckError(); // A pipe also ends when its app fails. This throws when the app said so.
            if ((size ?? given.StatSize) is >= 0 and var stated && copy.Length != stated) throw new IOException();
            copy.Position = 0;
            var written = modified is { } time ? DateTimeOffset.FromUnixTimeMilliseconds(time) : DateTimeOffset.UtcNow;
            return (new LocalFacts(false, 0, copy.Length, written.UtcTicks), new LocalReadStream(copy));
        }
        catch (Exception error)
        {
            copy?.Dispose();
            if (LocalWrites.FullVolume(error)) throw new InsufficientSpaceException(error);
            if (error is Java.Lang.Exception or IOException) throw Unread(name, error);
            throw;
        }
        finally { given.Close(); }
    }

    private static string CachePlace() => Path.Combine(Application.Context.CacheDir!.AbsolutePath, ResourceNames.NewId());

    /// <summary>An empty private copy, which is deleted when it is closed.</summary>
    internal static FileStream CacheCopy(FileShare share, FileOptions options) =>
        new(CachePlace(), FileMode.CreateNew, FileAccess.ReadWrite, share, bufferSize: 0, options | FileOptions.DeleteOnClose);

    /// <summary>The place for a private copy that the host writes or reads by path, in a new folder of its own; <see cref="DropCopy"/> deletes both.</summary>
    internal static string NewCopy(string name) => Path.Combine(Directory.CreateDirectory(CachePlace()).FullName, name);

    internal static void DropCopy(string? copy)
    {
        if (Path.GetDirectoryName(copy) is { } folder && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>Copies what the app that serves the file gives into the private copy.</summary>
    internal static async Task FillCopy(Uri source, string copy)
    {
        await using (var from = Application.Context.ContentResolver!.OpenInputStream(source) ?? throw new IOException())
        await using (var to = File.Create(copy))
            await from.CopyToAsync(to);
    }

    private static ParcelFileDescriptor Open(string address, string name, CancellationToken ct) =>
        Ask(address, name, (apps, uri, stop) => apps.OpenFileDescriptor(uri, ReadMode, stop) ?? throw new FileNotFoundException(), ct);

    // The app that serves the file may take its time to answer, so a cancel is passed on to it.
    private static T Ask<T>(string address, string name, Func<ContentResolver, Uri, CancellationSignal, T> question, CancellationToken ct)
    {
        using var stop = new CancellationSignal();
        using var cancelled = ct.Register(stop.Cancel);
        try
        {
            using var uri = Uri.Parse(address)!;
            return question(Application.Context.ContentResolver!, uri, stop);
        }
        catch (Exception error) when (error is Java.Lang.Exception or IOException)
        {
            ct.ThrowIfCancellationRequested();
            throw Unread(name, error);
        }
    }

    // A handle of its own, so that Android's can be closed at any time. No buffer: closing a buffered stream waits for a read that hangs.
    private static FileStream Contents(ParcelFileDescriptor given) =>
        new(new SafeFileHandle(given.Dup()!.DetachFd(), ownsHandle: true), FileAccess.Read, bufferSize: 0);

    // The text of a Java failure can hold the address, so the log gets only its kind and place.
    private static IOException Unread(string name, Exception error)
    {
        LogFiles.Result(nameof(SelectedFiles), ApiResult.Failed, name, RunLog.FailureTag(error));
        var reason = Text.Get(TextKey.FailLocalUnreadable);
        return new(name.Length == 0 ? reason : Text.Get(TextKey.PathFailure, (TextArg.Path, name), (TextArg.Message, reason)));
    }

    /// <summary>Android cannot hold a folder. A picked folder is checked before it is listed: without access to all files Android would list only a part.</summary>
    internal static void Check(string folder, LocalFacts expected)
    {
        FolderAccess.RequireAvailable(folder);
        if (LocalInventory.Read(folder) != expected) throw new ChangedUnderneathException(folder);
    }

    /// <summary>Publishes only a completed download, beside rather than over any existing item. What a stop leaves of it, the next start finds by its note.</summary>
    internal static async Task<string> Export(string directory, string name, Func<FileStream, Task> fill, string notes, ILog? log, CancellationToken ct)
    {
        if (LocalWrites.CheckedParts(name).Length != 1 || StageNames.IsStage(name)) throw new ArgumentException(Text.Get(TextKey.RequestFailed));
        var folder = FolderAccess.DirectoryPath(directory);
        try
        {
            var piece = StageNames.ForExport(folder);
            using var note = DownloadNote.Write(notes, piece, log);
            using var stage = new DownloadStage(piece, name, folder, StatxMetadata.Identity(folder));
            await stage.Fill(fill);
            return Path.Combine(folder, StageNames.PublishFree(name, leaf => stage.TryPublish(Path.Combine(folder, leaf)), ct));
        }
        catch (Exception e) when (LocalWrites.FullVolume(e)) { throw new InsufficientSpaceException(e); }
    }
}
