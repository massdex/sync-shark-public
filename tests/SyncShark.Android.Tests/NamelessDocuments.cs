namespace SyncShark.Android.Tests;

/// <summary>Documents of another app that does not tell their names; the one named <see cref="Broken"/> breaks off while it is written.</summary>
[ContentProvider(new[] { NamelessDocuments.Authority }, Exported = false)]
public sealed class NamelessDocuments : ContentProvider
{
    private const string Authority = "io.massdex.syncshark.tests.nameless";
    internal const string Broken = "broken.json";
    internal static string Folder = "";
    /// <summary>Android makes the provider with this one.</summary>
    public NamelessDocuments() { }
    /// <summary>The runtime takes over a provider that Java already has.</summary>
    public NamelessDocuments(IntPtr handle, global::Android.Runtime.JniHandleOwnership ownership) : base(handle, ownership) { }

    internal static string Address(string name) => ContentResolver.SchemeContent + "://" + Authority + "/" + name;

    /// <summary>There is nothing to prepare.</summary>
    public override bool OnCreate() => true;
    /// <summary>The app does not tell the type of a document.</summary>
    public override string? GetType(global::Android.Net.Uri uri) => null;
    /// <summary>Refuses the question for the name.</summary>
    public override global::Android.Database.ICursor? Query(global::Android.Net.Uri uri, string[]? p, string? s, string[]? args, string? order) => throw new Java.Lang.SecurityException("no name");
    /// <summary>The app under test only writes into a document that is there.</summary>
    public override global::Android.Net.Uri? Insert(global::Android.Net.Uri uri, ContentValues? values) => throw new NotSupportedException();
    /// <summary>The app under test never deletes a document of another app.</summary>
    public override int Delete(global::Android.Net.Uri uri, string? s, string[]? args) => throw new NotSupportedException();
    /// <summary>The app under test never changes what another app states.</summary>
    public override int Update(global::Android.Net.Uri uri, ContentValues? values, string? s, string[]? args) => throw new NotSupportedException();
    /// <summary>Opens the document for writing: a file in <see cref="Folder"/>, or a pipe that fails for <see cref="Broken"/>.</summary>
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
