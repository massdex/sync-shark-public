namespace SyncShark.Cli.Shared;

public sealed class CommandText
{
    public static string Removed(string effect, string id) => effect switch {
        Api.Removal.NeedsChoice => Text.Get(TextKey.OnlineOnlyRemoveChoices),
        "cancelled" => Text.Get(TextKey.ResultPairNotRemoved,(TextArg.Pair,id),(TextArg.Reason,OptionKeys.CancelValue)),
        "removed" => Text.Get(TextKey.ResultPairRemoved,(TextArg.Pair,id)),
        "forgotten" => Text.Get(TextKey.HumanResultForgotten), _ => throw new System.Text.Json.JsonException() };
    public static string Pair(PairDef pair) => Text.Get(pair.Rules.Paused ? TextKey.ResultPairLinePaused : TextKey.ResultPairLine,
        (TextArg.Pair, pair.Id), (TextArg.Name, pair.Name), (TextArg.LocalRoot, pair.LocalRoot), (TextArg.DropboxRoot, pair.RemoteRoot),
        (TextArg.Account, pair.ConnectionId), (TextArg.FirstRun, string.Join(' ', pair.Rules.FirstSyncs.Where(r => r.Path.Length == 0).Select(r => r.Differs + " " + r.OneSide))));
    public static string Excluded(Exclusion rule) => Text.Get(TextKey.ResultStatusExclusion,
        (TextArg.Side, Kept(rule.Kept)), (TextArg.Path, rule.Path));
    /// <summary>The wire and command word for a folder state.</summary>
    public static string Kept(Kept kept) => kept switch { Core.Contracts.Kept.Both => Api.FolderStateChange.NotSynced,
        Core.Contracts.Kept.Local => Api.FolderStateChange.PcOnly, _ => Api.FolderStateChange.DropboxOnly };
    public static string Ignores(PairDef pair) => string.Join(Environment.NewLine, pair.Rules.Ignores.Select(i =>
        Text.Get(TextKey.ResultIgnoreRuleLine, (TextArg.Value, IgnoreRule.Format(i)))).Prepend(
        Text.Get(TextKey.ResultIgnoreRulesHeader, (TextArg.Pair, pair.Id))).Append(Text.Get(TextKey.ResultIgnoreRulesDefaults)));
}
