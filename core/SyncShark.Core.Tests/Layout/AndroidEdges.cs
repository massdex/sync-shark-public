namespace SyncShark.Core.Tests.Layout;

/// <summary>What the modules of the Android app may use of the engine. The app is a client; its storage stands in for the engine's local feed and local writes. The listing that both may do is in <see cref="ModuleEdges"/>.</summary>
internal static class AndroidEdges
{
    internal static bool Allowed(string from, string to, string type, string name, bool member) =>
        to is "Contracts" or "Shared" or "Host" || to.StartsWith("Android", StringComparison.Ordinal) || (from, to, type, member ? name : null) is
            ("Android", "Dropbox", "DropboxHttp", null or "CreateClient") or
            ("Android", "Dropbox", "DropboxApi", null or ".ctor") or
            ("Android.Account", "Dropbox", "DropboxApi" or "IAuthorizer", null) or
            ("Android.Account", "Dropbox", "SignIn", null or "ClientId" or "RequiredScopes") or
            ("Android.Account", "Dropbox", "CredentialStore", null or ".ctor") or
            ("Android.Screens", "Store", "LaunchAppearance", null or "Read") or
            ("Android.Storage", "Act", "BinRoom", null or "Fits" or "Make") or
            ("Android.Storage", "Act", "DownloadNote", null or "Write") or
            ("Android.Storage", "Act", "LocalFileReads", null or "RootExists") or
            ("Android.Storage", "Store", "RecordKind", null or "Failed") or
            ("Android.Storage", "Store", "StoreBackup", null or "CopyTo") or
            ("Android.Storage", "Store", "IObservedStore", null or "ApplyLocalAsync" or "LocalAsync" or "PathsByLocalIdAsync" or "SubtreeAsync" or "UnreadFoldersAsync");
}
