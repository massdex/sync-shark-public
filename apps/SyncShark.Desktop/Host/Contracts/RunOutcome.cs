namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>How a run ended, as the host reports it.</summary>
public enum RunOutcome
{
    /// <summary>The run is still going.</summary>
    Running,

    /// <summary>The run completed.</summary>
    Completed,

    /// <summary>The run failed.</summary>
    Failed,

    /// <summary>Pause stopped the run at a checkpoint.</summary>
    StoppedByPause,

    /// <summary>The host stopped while the run was going.</summary>
    StoppedByHostStop,
    Unavailable,
}
