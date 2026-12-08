using System.Collections.Frozen;

namespace SyncShark.Host;

/// <summary>The one place that says which actions each notice reason offers, in display order.</summary>
internal static class NoticeActions
{
    internal const string Retry = "retry", Ignore = "ignore", Restore = "restore", DeleteRefusedVersion = "deleteRefusedVersion";
    private static readonly string[] Default = [Retry, Ignore], IgnoreOnly = [Ignore];
    // No Retry where the note waits for the item's own next observation or the decision gives the same answer on the same state;
    // derived notices store nothing, so they list nothing.
    private static readonly FrozenDictionary<string, string[]> Table = new Dictionary<string, string[]>
    {
        [nameof(TextKey.FailNameForbidden)] = IgnoreOnly, [nameof(TextKey.FailSkipped)] = IgnoreOnly,
        [nameof(TextKey.InfoFolderKept)] = IgnoreOnly, [nameof(TextKey.FailBothCopiesKept)] = IgnoreOnly,
        [nameof(TextKey.InfoNewestPcWon)] = IgnoreOnly, [nameof(TextKey.InfoNewestRemoteWon)] = IgnoreOnly, [nameof(TextKey.InfoTiePcWon)] = IgnoreOnly,
        [nameof(TextKey.InfoCapitalsDiffer)] = IgnoreOnly,
        [nameof(TextKey.InfoMovedTwice)] = IgnoreOnly, [nameof(TextKey.InfoMoveDeleted)] = IgnoreOnly, [nameof(TextKey.InfoMoveEdited)] = IgnoreOnly,
        [nameof(TextKey.FailRemovalLeftItems)] = IgnoreOnly,
        [nameof(TextKey.FailDropboxTooManyFiles)] = IgnoreOnly, [nameof(TextKey.FailDropboxNameRejected)] = IgnoreOnly,
        [nameof(TextKey.InfoAppearedOnPc)] = [], [nameof(TextKey.InfoAppearedInDropbox)] = []
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>A hidden notice offers Restore only; a bound refused version, which only an item row carries, adds Permanently delete.</summary>
    internal static string[] For(string reason, bool hidden, string? version) =>
        hidden ? [Restore] : [.. Table.GetValueOrDefault(reason, Default), .. version == null ? [] : new[] { DeleteRefusedVersion }];
}
