using System.Text.Json;

namespace SyncShark.Cli.Shared.Api;

/// <summary>
/// The notice action words and which of them a row or the filtered set offers. The host lists each notice's actions; a set action is
/// offered only when every summary of a non-empty filtered set allows it, so an empty set offers none.
/// </summary>
public static class NoticeOffer
{
    // Each action word is its member name in the wire's camel case, so the word and its name cannot drift apart.
    public static readonly string Retry = JsonNamingPolicy.CamelCase.ConvertName(nameof(Retry)), Ignore = JsonNamingPolicy.CamelCase.ConvertName(nameof(Ignore)), Restore = JsonNamingPolicy.CamelCase.ConvertName(nameof(Restore)),
        Exclude = JsonNamingPolicy.CamelCase.ConvertName(nameof(Exclude)), KeepDropboxOnly = JsonNamingPolicy.CamelCase.ConvertName(nameof(KeepDropboxOnly)),
        SyncAgain = JsonNamingPolicy.CamelCase.ConvertName(nameof(SyncAgain)), KeepNotSynced = JsonNamingPolicy.CamelCase.ConvertName(nameof(KeepNotSynced)),
        Rename = JsonNamingPolicy.CamelCase.ConvertName(nameof(Rename)), Swap = JsonNamingPolicy.CamelCase.ConvertName(nameof(Swap)),
        ChooseDevice = JsonNamingPolicy.CamelCase.ConvertName(nameof(ChooseDevice)), ChooseDropbox = JsonNamingPolicy.CamelCase.ConvertName(nameof(ChooseDropbox)),
        UseThisVersion = JsonNamingPolicy.CamelCase.ConvertName(nameof(UseThisVersion));
    /// <summary>Hide every issue on this one item until restored.</summary>
    public static readonly string Mute = JsonNamingPolicy.CamelCase.ConvertName(nameof(Mute));
    // The action is the wire name of the command that performs it, so it is derived from that command's input record.
    public static readonly string DeleteRefusedVersion = JsonNamingPolicy.CamelCase.ConvertName(nameof(SyncShark.Cli.Shared.Api.DeleteRefusedVersion));

    /// <summary>Whether the host lists the action for this notice or summary.</summary>
    public static bool Allows(ItemInfo item, string action) => item.Actions?.Contains(action) == true;

    /// <summary>Whether this item offers the action in the current view, with its required operands.</summary>
    public static bool Row(ItemInfo item, bool hidden, string action) =>
        !string.IsNullOrEmpty(item.Path) && Allows(item, action) && Eligible(action, hidden, item.Version);

    // A mixed action list may offer Retry in either view, but never delete without a version.
    internal static bool Eligible(string action, bool hidden, string? version) =>
        action == Retry || (action == Restore ? hidden : !hidden && (action != DeleteRefusedVersion || !string.IsNullOrEmpty(version)));

    /// <summary>Whether every summary of the non-empty filtered set allows the action.</summary>
    public static bool Set(IReadOnlyCollection<ItemInfo> scope, string action) => scope.Count > 0 && scope.All(s => Allows(s, action));

    /// <summary>A set action whose one question covers one host summary, as Rename and Swap do, needs the filtered set to be one summary.</summary>
    public static bool OneSet(IReadOnlyCollection<ItemInfo> scope, string action) => scope.Count == 1 && Set(scope, action);

    /// <summary>How many notices the summaries count.</summary>
    public static long Count(IEnumerable<ItemInfo> scope) => scope.Sum(s => s.Count ?? 0);
}
