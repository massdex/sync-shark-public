namespace SyncShark.Cli.Shared.Api;

public sealed record ItemList([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string View, string? After = null, string? Path = null) { public const string Notices = "notices", Ignored = "ignored", OnlineOnly = "onlineOnly", FolderKept = "folderKept"; }
