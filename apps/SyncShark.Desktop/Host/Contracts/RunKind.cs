namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The kind of a run in a pair's recent-runs list.</summary>
public enum RunKind
{
    /// <summary>The current or last AutoSync run.</summary>
    AutoSync,

    /// <summary>A full Repair the user asked for.</summary>
    RepairRequested,

    /// <summary>A full Repair the host started on its own.</summary>
    RepairAutomatic,
    Repair,
    Unavailable,
}
