namespace SyncShark.Core.Contracts;
public sealed class PathScope
{
    private readonly PrefixSet localBin = new();
    private readonly PrefixSet excluded;
    private static readonly IReadOnlyList<IgnoreRule> DefaultIgnores = IgnoreRule.Normalize(IgnoreRule.Parse(SettingsParser.Load().DefaultIgnoreRules));
    private readonly IReadOnlyList<IgnoreRule> ignores;
    public PathScope(PairDef pair, DriveType driveType)
    {
        ignores = pair.Rules.Ignores.Count == 0 ? DefaultIgnores : [.. DefaultIgnores, .. pair.Rules.Ignores];
        Exclusions = pair.Rules.Exclusions;
        var root = PathNames.NormalizeLocalPath(pair.LocalRoot);
        var bin = Path.Combine(Path.GetPathRoot(root)!, driveType == DriveType.Removable ? ResourceNames.RootBinFolder : ResourceNames.WindowsBinFolder);
        if (PathNames.RelativeUnderLocalRoot(root, bin) is { } rel) localBin.Add(PathNames.Key(rel));
        else if (PathNames.Same(root, bin) || PathNames.RelativeUnderLocalRoot(bin, root) is not null) localBin.Add(string.Empty);
        excluded = pair.Rules.ExcludedPaths();
    }
    public IReadOnlyList<Exclusion> Exclusions { get; }
    public bool CoversKey(Side side, string key) => excluded.ResponsibilityOverlaps(key, false) || side == Side.Local && InLocalBin(key);
    internal bool InLocalBin(string key) => localBin.ResponsibilityOverlaps(key,false);
    public bool HasRuleAtOrUnder(Side side, string key) => excluded.ResponsibilityOverlaps(key, true) || side == Side.Local && localBin.ResponsibilityOverlaps(key, true);
    public bool Excludes(string? localPath, string? remotePath, bool? isFolder) =>
        localPath is not null && Outside(Side.Local, localPath, isFolder) || remotePath is not null && Outside(Side.Remote, remotePath, isFolder);
    // A tombstone has no kind. Discard it only if neither kind can be in scope.
    internal bool Ignores(string path, bool? folder) => folder is bool known ? IgnoreRule.IsIgnored(path, known, ignores) :
        IgnoreRule.IsIgnored(path, false, ignores) && IgnoreRule.IsIgnored(path, true, ignores);
    private bool Outside(Side side, string path, bool? folder) => CoversKey(side, PathNames.Key(path)) || Ignores(path, folder);
}
