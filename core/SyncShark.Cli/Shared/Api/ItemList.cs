using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for item.list; GroupBy lists one row per group, and Group then pages that group's rows, filtered by Search. By Character, the
/// names reason is one group per first refused part of its refused path, keyed by that part; other reasons group as By Reason.</summary>
public sealed record ItemList([property: JsonRequired] string Pair, [property: JsonRequired] string View, string? After = null, string? Path = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupBy = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Group = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Search = null) { public const string Notices = "notices", Ignored = "ignored", OnlineOnly = "onlineOnly", FolderKept = "folderKept", ByReason = "reason", ByCharacter = "character"; }
