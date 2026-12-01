namespace SyncShark.Core.Contracts;
public sealed class PathScope
{
    private readonly PrefixSet localBin = new();
    private readonly PrefixSet excluded = new();
    private static readonly IReadOnlyList<IgnoreRule> DefaultIgnores = IgnoreRule.Normalize(IgnoreRule.Parse(SettingsParser.Load().DefaultIgnoreRules));
    private readonly PairRules rules;
    public PathScope(PairDef pair, DriveType driveType)
    {
        rules = pair.Rules;
        var root = PathNames.NormalizeLocalPath(pair.LocalRoot);
        var bin = Path.Combine(Path.GetPathRoot(root)!, driveType == DriveType.Removable ? ResourceNames.RootBinFolder : ResourceNames.WindowsBinFolder);
        if (PathNames.RelativeUnderLocalRoot(root, bin) is { } rel) localBin.Add(PathNames.Key(rel));
        else if (PathNames.Same(root, bin) || PathNames.RelativeUnderLocalRoot(bin, root) is not null) localBin.Add(string.Empty);
        foreach (var e in rules.Exclusions) excluded.Add(PathNames.Key(e.Path));
    }
    public IReadOnlyList<Exclusion> Exclusions => rules.Exclusions;
    public bool CoversKey(Side side, string key) => excluded.ResponsibilityOverlaps(key, false) || side == Side.Local && localBin.ResponsibilityOverlaps(key, false);
    public bool HasRuleAtOrUnder(Side side, string key) => excluded.ResponsibilityOverlaps(key, true) || side == Side.Local && localBin.ResponsibilityOverlaps(key, true);
    public bool Excludes(string? localPath, string? remotePath, bool isFolder) =>
        localPath is not null && Outside(Side.Local, localPath, isFolder) || remotePath is not null && Outside(Side.Remote, remotePath, isFolder);
    private bool Outside(Side side, string path, bool folder) => CoversKey(side, PathNames.Key(path)) || IgnoreRule.IsIgnored(path, folder, DefaultIgnores) || IgnoreRule.IsIgnored(path, folder, rules.Ignores);
}
