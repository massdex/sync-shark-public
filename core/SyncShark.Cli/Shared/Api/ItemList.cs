namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for item.list; GroupBy lists one row per group, and Group then pages that group's rows, filtered by Search.</summary>
public sealed record ItemList([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string View, string? After = null, string? Path = null, string? GroupBy = null, string? Group = null, string? Search = null) { public const string Notices = "notices", Ignored = "ignored", OnlineOnly = "onlineOnly", FolderKept = "folderKept", ByReason = "reason"; }
