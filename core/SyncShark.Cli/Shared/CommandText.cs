using System.Globalization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

/// <summary>The lines the command line prints for pairs, their rules and the outcome of an action.</summary>
public sealed class CommandText
{
    /// <summary>A number as the command line prints it, the same in every region.</summary>
    internal static string Count(long number) => number.ToString(CultureInfo.InvariantCulture);
    /// <summary>How removing a pair ended, or the choices it needs first.</summary>
    public static string Removed(string effect, string name) => effect switch {
        Api.Removal.NeedsChoice => Text.Get(TextKey.OnlineOnlyRemoveChoices),
        Api.ApiResult.Cancelled => Text.Get(TextKey.ResultPairNotRemoved,(TextArg.Pair,name)),
        Api.Removal.Removed => Text.Get(TextKey.ResultPairRemoved,(TextArg.Pair,name)), _ => throw new System.Text.Json.JsonException() };
    /// <summary>One line with a pair's id, name, folders, account and first-sync choice.</summary>
    public static string Pair(PairDef pair)
    {
        var line = Text.Get(pair.Provider == PairDef.GoogleDrive ? TextKey.ResultDrivePairLine : TextKey.ResultPairLine,
            (TextArg.Pair, pair.Id), (TextArg.Name, pair.Name), (TextArg.LocalRoot, pair.LocalRoot),
            (TextArg.DropboxRoot, pair.RemoteRoot), (TextArg.Path, pair.RemoteRootId ?? string.Empty),
            (TextArg.Account, pair.ConnectionId), (TextArg.FirstRun, string.Join(' ', pair.Rules.FirstSyncs.Where(r => r.Path.Length == 0).Select(r => r.Differs + " " + r.OneSide))));
        return pair.Rules.Paused ? Text.Get(TextKey.ResultPairLinePaused, (TextArg.Value, line)) : line;
    }
    /// <summary>One line for an item left out of sync, with the side that keeps it.</summary>
    public static string Excluded(Exclusion rule) => Text.Get(TextKey.ResultStatusExclusion,
        (TextArg.Side, Kept(rule.Kept)), (TextArg.Path, rule.Path));
    /// <summary>The wire and command word for a folder state.</summary>
    public static string Kept(Kept kept) => Api.FolderStateChange.Word(kept);
    private static readonly Dictionary<string, TextKey> Outcomes = new() {
        [Api.NoticeActionResult.Changed] = TextKey.OutcomeChanged, [Api.NoticeActionResult.OnPc] = TextKey.OutcomeOnPc,
        [Api.NoticeActionResult.Word(RenameOutcome.Clash)] = TextKey.OutcomeClash, [Api.NoticeActionResult.Word(RenameOutcome.Unusable)] = TextKey.OutcomeUnusable,
        [Api.NoticeActionResult.Word(RenameOutcome.Refused)] = TextKey.OutcomeRefused, [Api.NoticeActionResult.Word(RenameOutcome.TooMany)] = TextKey.OutcomeTooMany,
        [Api.NoticeActionResult.Word(RenameOutcome.Busy)] = TextKey.OutcomeBusy, [Api.NoticeActionResult.Word(RenameOutcome.Unconfirmed)] = TextKey.OutcomeUnconfirmed };
    /// <summary>Why a notice action was not done, for an outcome word the host replies; a word from a newer host shows as itself.</summary>
    public static string Outcome(string word) => Refusal(word) ?? word;
    /// <summary>Why a notice row is not done, or null for an outcome word that is not a refusal (such as a Save's planned effect).</summary>
    public static string? Refusal(string word) => Outcomes.TryGetValue(word, out var key) ? Text.Get(key) : null;
    /// <summary>The ignore rules of a pair, one to a line, with a heading; the last is the one that holds in every pair, with its reason.</summary>
    public static string Ignores(PairDef pair) => string.Join(Environment.NewLine, pair.Rules.Ignores.Select(IgnoreRule.Format)
        .Concat((pair.Rules.GlobalIgnores ?? []).Select(rule => IgnoreRule.Format(rule) + "  " + CliSyntax.Verb(CommandKeys.SettingsIgnores)))
        .Append(IgnoreRule.Format(IgnoreRule.Reserved) + "  " + Text.Get(TextKey.ReservedFolderReason)).Select(rule =>
        Text.Get(TextKey.ResultIgnoreRuleLine, (TextArg.Value, rule))).Prepend(
        Text.Get(TextKey.ResultIgnoreRulesHeader, (TextArg.Pair, pair.Name))));
}
