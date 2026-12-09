using System.Collections.Frozen;
using System.Text.Json;

namespace SyncShark.Host;

/// <summary>The one place that says which actions each notice reason offers, in display order.</summary>
internal static class NoticeActions
{
    // Each action word is its member name in the wire's camel case, so the word and its name cannot drift apart.
    internal static readonly string Retry = JsonNamingPolicy.CamelCase.ConvertName(nameof(Retry)), Ignore = JsonNamingPolicy.CamelCase.ConvertName(nameof(Ignore)), Restore = JsonNamingPolicy.CamelCase.ConvertName(nameof(Restore)),
        Exclude = JsonNamingPolicy.CamelCase.ConvertName(nameof(Exclude)), KeepDropboxOnly = JsonNamingPolicy.CamelCase.ConvertName(nameof(KeepDropboxOnly)),
        SyncAgain = JsonNamingPolicy.CamelCase.ConvertName(nameof(SyncAgain)), KeepNotSynced = JsonNamingPolicy.CamelCase.ConvertName(nameof(KeepNotSynced)),
        Rename = JsonNamingPolicy.CamelCase.ConvertName(nameof(Rename)), Swap = JsonNamingPolicy.CamelCase.ConvertName(nameof(Swap));
    // The action is the wire name of the command that performs it, so it is derived from that command's input record.
    internal static readonly string DeleteRefusedVersion = JsonNamingPolicy.CamelCase.ConvertName(nameof(SyncShark.Cli.Shared.Api.DeleteRefusedVersion));
    private static readonly string[] Default = [Retry, Ignore], IgnoreOnly = [Ignore], RetryExclude = [Retry, Exclude, Ignore], ExcludeOnly = [Exclude, Ignore];
    // No Retry where the note waits for the item's own next observation or the decision gives the same answer on the same state;
    // derived notices store nothing, so they offer only the Save that settles them.
    private static readonly FrozenDictionary<string, string[]> Table = new Dictionary<string, string[]>
    {
        [nameof(TextKey.FailNameForbidden)] = [Rename, KeepDropboxOnly, Ignore], [nameof(TextKey.FailSkipped)] = ExcludeOnly,
        [nameof(TextKey.FailLocalUnreadable)] = RetryExclude, [nameof(TextKey.FailRemoteUnreadable)] = RetryExclude,
        [nameof(TextKey.FailLocalInUse)] = RetryExclude, [nameof(TextKey.FailLocalInUseOrAccessDenied)] = RetryExclude, [nameof(TextKey.FailLocalNoSpace)] = RetryExclude,
        [nameof(TextKey.RecycleFailed)] = RetryExclude, [nameof(TextKey.RecycleUnavailable)] = RetryExclude, [nameof(TextKey.FailKindDiffers)] = RetryExclude,
        [nameof(TextKey.InfoFolderKept)] = IgnoreOnly, [nameof(TextKey.FailBothCopiesKept)] = ExcludeOnly,
        [nameof(TextKey.InfoNewestPcWon)] = IgnoreOnly, [nameof(TextKey.InfoNewestRemoteWon)] = IgnoreOnly, [nameof(TextKey.InfoTiePcWon)] = IgnoreOnly,
        [nameof(TextKey.InfoCapitalsDiffer)] = IgnoreOnly,
        [nameof(TextKey.InfoMovedTwice)] = IgnoreOnly, [nameof(TextKey.InfoMoveDeleted)] = IgnoreOnly, [nameof(TextKey.InfoMoveEdited)] = IgnoreOnly,
        [nameof(TextKey.FailRemovalLeftItems)] = IgnoreOnly,
        [nameof(TextKey.DownloadIncomplete)] = RetryExclude, [nameof(TextKey.DownloadHashMismatch)] = RetryExclude, [nameof(TextKey.DownloadRevisionMismatch)] = RetryExclude,
        [nameof(TextKey.DropboxRefused)] = RetryExclude, [nameof(TextKey.ClashNameTaken)] = RetryExclude,
        [nameof(TextKey.FailDropboxTooManyFiles)] = ExcludeOnly, [nameof(TextKey.FailDropboxNoPermission)] = RetryExclude, [nameof(TextKey.FailDropboxNoSpace)] = RetryExclude,
        [nameof(TextKey.FailDropboxNameRejected)] = ExcludeOnly,
        [nameof(TextKey.InfoAppearedOnPc)] = [SyncAgain, KeepNotSynced], [nameof(TextKey.InfoAppearedInDropbox)] = [SyncAgain, KeepNotSynced]
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>A hidden notice offers Restore only; a bound refused version, which only an item row carries, adds Permanently delete.</summary>
    internal static string[] For(string reason, bool hidden, string? version) =>
        hidden ? [Restore] : [.. Table.GetValueOrDefault(reason, Default), .. version == null ? [] : new[] { DeleteRefusedVersion }];

    /// <summary>A Character group and its rows hold one refused part, so they add Swap character to the names reason's actions.</summary>
    internal static string[] ForPart(bool hidden) => hidden ? For(nameof(TextKey.FailNameForbidden), hidden, null) : [.. For(nameof(TextKey.FailNameForbidden), hidden, null), Swap];

    /// <summary>Whether a reason is derived from the rules and the records rather than stored on the row.</summary>
    internal static bool Derived(string reason) => reason is nameof(TextKey.InfoAppearedOnPc) or nameof(TextKey.InfoAppearedInDropbox);
}
