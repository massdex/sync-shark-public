namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>In-memory configuration and scenario data for one released-command target.</summary>
public sealed record ReleasedPair(string Id, string Name, string Local, string Remote, string Account, string FirstSync)
{
    /// <summary>Selection and collection membership use the host identity, not mutable status or rules.</summary>
    public bool Equals(ReleasedPair? other) => other != null && Id == other.Id;
    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);

    /// <summary>Count only notices that still require attention.</summary>
    public int OpenNoticeCount => Notices.Count(n => !n.Ignored);
    internal static string Policy(FirstSyncRule rule) => rule switch { FirstSyncRule.ThisPcWins => "pc", FirstSyncRule.DropboxWins => "dropbox", _ => "newest" };
    /// <summary>Whether this pair participates in live sync.</summary>
    public bool Enabled { get; internal set; } = true;
    /// <summary>Whether the fixture has paused this pair independently of its enabled setting.</summary>
    public bool Paused { get; internal set; }
    /// <summary>The canonical semicolon-separated ignore rules for this pair.</summary>
    public string Rules { get; internal set; } = string.Empty;
    /// <summary>The side-specific paths excluded from this pair without removing copies.</summary>
    public List<(string Side, string Path)> Exclusions { get; } = new();
    /// <summary>The fixture notices for this pair, including ignored rows.</summary>
    public List<ReleasedNotice> Notices { get; } = new();
    /// <summary>The reported last Repair finish time, or null if none was reported.</summary>
    public string? LastRepairFinish { get; internal set; }
    /// <summary>Host-provided problem text for the pair, if any.</summary>
    public string? Problem { get; internal set; }
}

/// <summary>Carries notice text, an optional actionable path, and any version-bound delete token.</summary>
public sealed record ReleasedNotice(string Text, string? Path, string? Version, bool Ignored = false);
