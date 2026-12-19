namespace SyncShark.Core.Contracts;
public sealed class PathScope
{
    private readonly bool volumeRoot;
    private readonly PrefixSet localBin = new();
    private readonly PrefixSet excluded;
    private static readonly IReadOnlyList<IgnoreRule> DefaultIgnores = IgnoreRule.Normalize(IgnoreRule.Parse(SettingsParser.Load().DefaultIgnoreRules));
    private readonly IReadOnlyList<IgnoreRule> ignores;
    private readonly Dictionary<string, FirstSyncRange> ranges = new(StringComparer.Ordinal);
    internal static DriveType EffectiveType(string root, DriveType? stored) => stored ?? new DriveInfo(Path.GetPathRoot(root)!).DriveType;
    /// <summary>Protects the bin selected for this pairing, using the live drive for unclassified roots.</summary>
    public PathScope(PairDef pair) : this(pair, EffectiveType(pair.LocalRoot, pair.LocalDriveType)) { }
    /// <summary>Computes scope with an explicit drive classification.</summary>
    public PathScope(PairDef pair, DriveType driveType)
    {
        ignores = pair.Rules.Ignores.Count == 0 ? DefaultIgnores : [.. DefaultIgnores, .. pair.Rules.Ignores];
        Exclusions = pair.Rules.Exclusions;
        var root = PathNames.NormalizeLocalPath(pair.LocalRoot);
        void Protect(string bin)
        {
            if (PathNames.RelativeUnderLocalRoot(root, bin) is { } rel) localBin.Add(PathNames.Key(rel));
            else if (PathNames.SameSpelling(root, bin) || PathNames.RelativeUnderLocalRoot(bin, root) is not null) localBin.Add(string.Empty);
        }
        var volume = Path.GetPathRoot(root)!;
        volumeRoot = false;
        Protect(Path.Combine(volume, driveType == DriveType.Removable ? ResourceNames.RootBinFolder : ResourceNames.WindowsBinFolder));
#if WINDOWS
        Protect(ResourceNames.RecoveryRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        volumeRoot = PathNames.SameSpelling(root, volume);
        if (root.AsSpan(volume.Length).StartsWith(ResourceNames.VolumeBinPrefix, StringComparison.OrdinalIgnoreCase)) localBin.Add(string.Empty);
#endif
        excluded = pair.Rules.ExcludedPaths();
        foreach (var range in pair.Rules.FirstSyncs) ranges[PathNames.Key(range.Path)] = range;
    }
    public IReadOnlyList<Exclusion> Exclusions { get; }
    public bool CoversKey(Side side, string key) => excluded.ResponsibilityOverlaps(key, false) || side == Side.Local && InLocalBin(key);
    internal bool InLocalBin(string key) => localBin.ResponsibilityOverlaps(key,false) ||
        volumeRoot && key.StartsWith(ResourceNames.VolumeBinPrefix, StringComparison.OrdinalIgnoreCase);
    public bool HasRuleAtOrUnder(Side side, string key) => excluded.ResponsibilityOverlaps(key, true) || side == Side.Local && (InLocalBin(key) || localBin.ResponsibilityOverlaps(key, true));
    /// <summary>Outside the synced scope: under or at a rule, in the PC Recycle Bin, ignored or a stage name. Nothing here is decided or acted on.</summary>
    public bool Excludes(string? localPath, string? remotePath, bool? isFolder) =>
        localPath is not null && Outside(Side.Local, localPath, isFolder) || remotePath is not null && Outside(Side.Remote, remotePath, isFolder);
    /// <summary>Not observed: as Excludes, except that a rule's own root stays observed on both sides.</summary>
    public bool Hides(string? localPath, string? remotePath, bool? isFolder) =>
        localPath is not null && Unobserved(Side.Local, localPath, isFolder) || remotePath is not null && Unobserved(Side.Remote, remotePath, isFolder);
    /// <summary>True when key is exactly a rule path that no other rule covers: its row is observed but never decided.</summary>
    public bool IsRuleRoot(string key) => key.Length != 0 && excluded.Covers(key) && !excluded.CoversAbove(key);
    /// <summary>The deepest pending first sync covering key, or null; one lookup per ancestor and none when nothing is pending.</summary>
    public FirstSyncRange? Range(string key)
    {
        if (ranges.Count == 0) return null;
        if (ranges.TryGetValue(key, out var own)) return own;
        foreach (var ancestor in PathNames.Ancestors(key))
            if (ranges.TryGetValue(ancestor, out var range)) return range;
        return ranges.GetValueOrDefault(string.Empty);
    }
    // A tombstone has no kind. Discard it only if neither kind can be in scope.
    internal bool Ignores(string path, bool? folder) => folder is bool known ? IgnoreRule.IsIgnored(path, known, ignores) :
        IgnoreRule.IsIgnored(path, false, ignores) && IgnoreRule.IsIgnored(path, true, ignores);
    private bool Outside(Side side, string path, bool? folder) => CoversKey(side, PathNames.Key(path)) || Ignores(path, folder);
    private bool Unobserved(Side side, string path, bool? folder) => HidesKey(side, PathNames.Key(path)) || Ignores(path, folder);
    /// <summary>Strictly under a rule, or in the PC Recycle Bin: a rule's own root stays visible.</summary>
    public bool HidesKey(Side side, string key) => excluded.CoversAbove(key) || side == Side.Local && InLocalBin(key);
}
