namespace SyncShark.Cli.Shared;

public sealed class CommandText
{
    public static string Pair(PairDef pair) => Text.Get(pair.Enabled ? TextKey.ResultPairLine : TextKey.ResultPairLineOff,
        (TextArg.Pair, pair.Id), (TextArg.Name, pair.Name), (TextArg.LocalRoot, pair.LocalRoot), (TextArg.DropboxRoot, pair.RemoteRoot),
        (TextArg.Account, pair.ConnectionId), (TextArg.FirstRun, pair.FirstSyncPolicy.ToString()));
    public static string Excluded(Exclusion rule) => Text.Get(TextKey.ResultStatusExclusion,
        (TextArg.Side, rule.Side == Side.Local ? "local" : "dropbox"), (TextArg.Path, rule.Path));
    public static string Ignores(PairDef pair) => string.Join(Environment.NewLine, pair.Rules.Ignores.Select(i =>
        Text.Get(TextKey.ResultIgnoreRuleLine, (TextArg.Value, IgnoreRule.Format(i)))).Prepend(
        Text.Get(TextKey.ResultIgnoreRulesHeader, (TextArg.Pair, pair.Id))).Append(Text.Get(TextKey.ResultIgnoreRulesDefaults)));
}
