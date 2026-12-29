using System.Collections.Concurrent;
using Android.OS;
using Android.OS.Storage;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Android.Tests;

/// <summary>Files that another app gives to Android's own window. An address ends in a number; what the app states about the file is up to the test.</summary>
[ContentProvider(new[] { SelectedDocuments.Authority }, Exported = false)]
public sealed class SelectedDocuments : ContentProvider
{
    private const string Authority = "io.massdex.syncshark.tests.selected";
    private static readonly ConcurrentDictionary<string, Document> Documents = new();
    private static int last;

    /// <summary>Android makes the provider with this one.</summary>
    public SelectedDocuments() { }
    /// <summary>The runtime takes over a provider that Java already has.</summary>
    public SelectedDocuments(IntPtr handle, global::Android.Runtime.JniHandleOwnership ownership) : base(handle, ownership) { }

    /// <summary>What the app states, null for what it does not, how it opens the file, and what it does before it states anything; that gets the signal
    /// of a cancel, null when the asker gave none.</summary>
    internal sealed record Document(string? Name, long? Size, long? Modified, Func<ParcelFileDescriptor> Open, Action<CancellationSignal?>? Asked = null);

    internal static string Serve(Document document)
    {
        var id = Interlocked.Increment(ref last).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Documents[id] = document;
        return ContentResolver.SchemeContent + "://" + Authority + "/document/" + id;
    }

    internal static ParcelFileDescriptor OnDisk(string path) => ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly)!;

    /// <summary>A pipe that gives the bytes and then ends, with the failure if there is one. It stays open until <paramref name="end"/>.</summary>
    internal static ParcelFileDescriptor Pipe(byte[] bytes, string? failure = null, Task? end = null)
    {
        var pipe = ParcelFileDescriptor.CreateReliablePipe()!;
        _ = Task.Run(async () =>
        {
            try
            {
                using (var to = new FileStream(new SafeFileHandle(pipe[1].Fd, ownsHandle: false), FileAccess.Write, bufferSize: 0)) await to.WriteAsync(bytes);
                if (end != null) await end;
            }
            finally
            {
                if (failure == null) pipe[1].Close();
                else pipe[1].CloseWithError(failure);
            }
        });
        return pipe[0];
    }

    /// <summary>An imitated file with these bytes never answers a read. Only the end of its process ends the read, so it belongs in the other one.</summary>
    internal static readonly byte[] Unanswered = [0];

    /// <summary>Stands in the cache, which both processes share, once a read of such a file has begun.</summary>
    internal static string ReadBegun => Path.Combine(global::Android.App.Application.Context.CacheDir!.AbsolutePath, nameof(ReadBegun));

    /// <summary>A file that its app only imitates: Android asks the app for each part of it.</summary>
    internal static ParcelFileDescriptor Imitated(byte[] bytes) =>
        ((StorageManager)global::Android.App.Application.Context.GetSystemService(Context.StorageService)!)
            .OpenProxyFileDescriptor(ParcelFileMode.ReadOnly, new Parts(bytes), new Handler(Looper.MainLooper!));

    private sealed class Parts(byte[] bytes) : ProxyFileDescriptorCallback
    {
        public override long OnGetSize() => bytes.Length;
        public override int OnRead(long offset, int size, byte[]? data)
        {
            if (bytes.SequenceEqual(Unanswered))
            {
                File.WriteAllBytes(ReadBegun, []);
                using var hold = new ManualResetEventSlim();
                hold.Wait();
            }
            var count = (int)Math.Clamp(bytes.Length - offset, 0, size);
            Array.Copy(bytes, offset, data!, 0, count);
            return count;
        }
        public override void OnRelease() { }
    }

    /// <summary>There is nothing to prepare.</summary>
    public override bool OnCreate() => true;
    /// <summary>The app does not tell the type of a document.</summary>
    public override string? GetType(global::Android.Net.Uri uri) => null;
    /// <summary>One row with what the document states; what it does not state has no column.</summary>
    public override global::Android.Database.ICursor? Query(global::Android.Net.Uri uri, string[]? projection, string? selection, string[]? args, string? order)
    {
        var document = Documents[uri.LastPathSegment!];
        var stated = new List<(string Column, Java.Lang.Object Value)>();
        if (document.Name is { } name) stated.Add((global::Android.Provider.IOpenableColumns.DisplayName, new Java.Lang.String(name)));
        if (document.Size is { } size) stated.Add((global::Android.Provider.IOpenableColumns.Size, Java.Lang.Long.ValueOf(size)!));
        if (document.Modified is { } modified) stated.Add((global::Android.Provider.DocumentsContract.Document.ColumnLastModified, Java.Lang.Long.ValueOf(modified)!));
        var row = new global::Android.Database.MatrixCursor(stated.Select(s => s.Column).ToArray());
        row.AddRow(stated.Select(s => s.Value).ToArray());
        return row;
    }
    /// <summary>The same, after the document has done what it does when it is asked.</summary>
    public override global::Android.Database.ICursor? Query(global::Android.Net.Uri uri, string[]? projection, string? selection, string[]? args, string? order, CancellationSignal? stop)
    {
        Documents[uri.LastPathSegment!].Asked?.Invoke(stop);
        return Query(uri, projection, selection, args, order);
    }
    /// <summary>Opens the document as the test has set it.</summary>
    public override ParcelFileDescriptor? OpenFile(global::Android.Net.Uri uri, string mode) => Documents[uri.LastPathSegment!].Open();
    /// <summary>The app under test only reads a picked document.</summary>
    public override global::Android.Net.Uri? Insert(global::Android.Net.Uri uri, ContentValues? values) => throw new NotSupportedException();
    /// <summary>The app under test never deletes a picked document.</summary>
    public override int Delete(global::Android.Net.Uri uri, string? s, string[]? args) => throw new NotSupportedException();
    /// <summary>The app under test never changes what another app states.</summary>
    public override int Update(global::Android.Net.Uri uri, ContentValues? values, string? s, string[]? args) => throw new NotSupportedException();
}
