namespace SyncShark.Android.Tests;

/// <summary>Documents of another app that does not tell their names; the one named <see cref="Broken"/> breaks off while it is written.</summary>
[ContentProvider(new[] { NamelessDocuments.Authority }, Exported = false)]
public sealed class NamelessDocuments : ContentProvider
{
    private const string Authority = "io.massdex.syncshark.tests.nameless";
    internal const string Broken = "broken.json";
    internal static string Folder = "";
    public NamelessDocuments() { }
    public NamelessDocuments(IntPtr handle, global::Android.Runtime.JniHandleOwnership ownership) : base(handle, ownership) { }

    internal static string Address(string name) => ContentResolver.SchemeContent + "://" + Authority + "/" + name;

    public override bool OnCreate() => true;
    public override string? GetType(global::Android.Net.Uri uri) => null;
    public override global::Android.Database.ICursor? Query(global::Android.Net.Uri uri, string[]? p, string? s, string[]? args, string? order) => throw new Java.Lang.SecurityException("no name");
    public override global::Android.Net.Uri? Insert(global::Android.Net.Uri uri, ContentValues? values) => throw new NotSupportedException();
    public override int Delete(global::Android.Net.Uri uri, string? s, string[]? args) => throw new NotSupportedException();
    public override int Update(global::Android.Net.Uri uri, ContentValues? values, string? s, string[]? args) => throw new NotSupportedException();
    public override global::Android.OS.ParcelFileDescriptor? OpenFile(global::Android.Net.Uri uri, string mode)
    {
        if (uri.LastPathSegment != Broken)
            return global::Android.OS.ParcelFileDescriptor.Open(new Java.IO.File(Folder, uri.LastPathSegment!),
                global::Android.OS.ParcelFileMode.WriteOnly | global::Android.OS.ParcelFileMode.Create | global::Android.OS.ParcelFileMode.Truncate);
        // Nobody reads this pipe, so the first write fails.
        var pipe = global::Android.OS.ParcelFileDescriptor.CreatePipe()!;
        pipe[0].Close();
        return pipe[1];
    }
}
