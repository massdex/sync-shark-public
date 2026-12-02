namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>Whether a run's lines are still kept by the host.</summary>
public enum RunLinesStatus
{
    /// <summary>The lines are available.</summary>
    Available,

    /// <summary>The host no longer keeps this run's lines.</summary>
    Unavailable,

    /// <summary>The host refused to read the lines; the result carries its reason.</summary>
    Refused,
}
