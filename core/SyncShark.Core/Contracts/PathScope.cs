namespace SyncShark.Core.Contracts;
/// <summary>Answers for one pair which paths take part in sync and which pending first sync covers them.</summary>
public sealed class PathScope
{
    private readonly bool volumeRoot, inReserved;
    private readonly PrefixSet localBin = new();
    private readonly PrefixSet excluded;
    // Folders whose copy on that side goes once they have synced.
    private readonly PrefixSet localLeaving = new(), remoteLeaving = new();
    private readonly IReadOnlyList<IgnoreRule> ignores;
    private readonly Dictionary<string, FirstSyncRange> ranges = new(StringComparer.Ordinal);
    internal static DriveType EffectiveType(string root, DriveType? stored) => stored ?? new DriveInfo(Path.GetPathRoot(root)!).DriveType;
    /// <summary>Protects the bin selected for this pairing, using the live drive for unclassified roots.</summary>
    public PathScope(PairDef pair) : this(pair, EffectiveType(pair.LocalRoot, pair.LocalDriveType)) { }
    /// <summary>Computes scope with an explicit drive classification.</summary>
    public PathScope(PairDef pair, DriveType driveType)
    {
        ignores = pair.Rules.InForce();
        Rules = pair.Rules;
        var root = PathNames.NormalizeLocalPath(pair.LocalRoot);
        // Where a backslash is no separator it can be part of a name, so there the device folder is asked as its names are stored.
        var device = Path.DirectorySeparatorChar == '\\' ? root : RelativePaths.StoredPath(root.Trim('/'));
        // A rule reads a path below a root, so the separators around these two go first.
        inReserved = new[] { device, pair.RemoteRoot }.Any(own => IgnoreRule.IsIgnored(own.Trim('/', '\\'), true, [IgnoreRule.Reserved]));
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
        if (InVolumeBin(root.AsSpan(volume.Length))) localBin.Add(string.Empty);
#endif
        excluded = pair.Rules.ExcludedPaths();
        foreach (var range in pair.Rules.FirstSyncs) ranges[PathNames.Key(range.Path)] = range;
        foreach (var removal in pair.Rules.Removals)
            if (!removal.Started) (removal.Side == Side.Local ? localLeaving : remoteLeaving).Add(PathNames.Key(removal.Path));
    }
    /// <summary>The pair's left-out folders and files.</summary>
    public IReadOnlyList<Exclusion> Exclusions => Rules.Exclusions;
    /// <summary>The rules that this scope was made from.</summary>
    public PairRules Rules { get; }
    /// <summary>True when key is at or under a rule or, on the PC, in a recovery or recycle bin.</summary>
    public bool CoversKey(Side side, string key) => excluded.ResponsibilityOverlaps(key, false) || side == Side.Local && InLocalBin(key);
    internal bool InLocalBin(string key) => localBin.ResponsibilityOverlaps(key,false) ||
        volumeRoot && InVolumeBin(key);
    private static bool InVolumeBin(ReadOnlySpan<char> underVolume) => underVolume.Length >= ResourceNames.VolumeBinPrefix.Length &&
        PathNames.SameSpelling(underVolume[..ResourceNames.VolumeBinPrefix.Length], ResourceNames.VolumeBinPrefix);
    /// <summary>True when key is covered as in CoversKey, or when a rule or a PC bin lies below it.</summary>
    public bool HasRuleAtOrUnder(Side side, string key) => excluded.ResponsibilityOverlaps(key, true) || side == Side.Local && (InLocalBin(key) || localBin.ResponsibilityOverlaps(key, true));
    /// <summary>Outside the synced scope: under or at a rule, in the PC Recycle Bin, ignored or a stage name. Nothing here is decided or acted on.</summary>
    public bool Excludes(string? localPath, string? remotePath, bool? isFolder) =>
        localPath is not null && Outside(Side.Local, localPath, isFolder) || remotePath is not null && Outside(Side.Remote, remotePath, isFolder);
    /// <summary>As Excludes for a path on the PC, except that what lies in a bin is not meant, whatever the rules say of it.</summary>
    internal bool ExcludesOutsideBin(string localPath, bool isFolder)
    {
        var key = PathNames.Key(localPath);
        return !InLocalBin(key) && (excluded.ResponsibilityOverlaps(key, false) || Ignores(localPath, isFolder));
    }
    /// <summary>Not observed: as Excludes, except that a rule's own root stays observed on both sides.</summary>
    public bool Hides(string? localPath, string? remotePath, bool? isFolder) =>
        localPath is not null && Unobserved(Side.Local, localPath, isFolder) || remotePath is not null && Unobserved(Side.Remote, remotePath, isFolder);
    /// <summary>The Dropbox entry under its path in the pair, or null when it lies outside the pair's trimmed root, is a download stage or is not observed.</summary>
    public RemoteSeen? InPair(string remoteRoot, RemoteSeen entry) =>
        PathNames.RelativeUnderDropboxRoot(remoteRoot, entry.Path) is { } path && !StageNames.IsStage(PathNames.Name(path)) && !Hides(null, path, entry.Facts?.IsFolder)
            ? entry with { Path = path } : null;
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
    /// <summary>True when key is in, or is a folder above, a folder whose copy on side goes once it has synced. An item missing there is
    /// not a deletion.</summary>
    internal bool Leaves(Side side, string key) => (side == Side.Local ? localLeaving : remoteLeaving).Overlaps(key);
    /// <summary>True when the row is missing on the side that a waiting removal empties: the copy kept on the other side is not a deletion.</summary>
    internal bool Keeps(ItemRow r) => r.Local == null && Leaves(Side.Local, r.Key) || r.Remote == null && Leaves(Side.Remote, r.Key);
    /// <summary>True when only the side that keeps the folder has the item: nothing of it goes to the side that a waiting removal empties.</summary>
    // Asked only for an item without a record: with one, a folder ticked again would take what is missing there for deleted.
    internal bool StaysAlone(string key, bool local, bool remote) => local != remote && (local ? remoteLeaving : localLeaving).Covers(key);
    // A tombstone has no kind. Discard it only if neither kind can be in scope.
    internal bool Ignores(string path, bool? folder) => inReserved ? path.Length != 0 : folder is bool known ? IgnoreRule.IsIgnored(path, known, ignores) :
        IgnoreRule.IsIgnored(path, false, ignores) && IgnoreRule.IsIgnored(path, true, ignores);
    private bool Outside(Side side, string path, bool? folder) => CoversKey(side, PathNames.Key(path)) || Ignores(path, folder);
    private bool Unobserved(Side side, string path, bool? folder) => HidesKey(side, PathNames.Key(path)) || Ignores(path, folder);
    /// <summary>Strictly under a rule, or in the PC Recycle Bin: a rule's own root stays visible.</summary>
    public bool HidesKey(Side side, string key) => excluded.CoversAbove(key) || side == Side.Local && InLocalBin(key);
}
