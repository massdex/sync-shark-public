namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The outcome of a changing host call.</summary>
public enum ChangeOutcome
{
    /// <summary>The change completed inside the request.</summary>
    Done,

    /// <summary>The host refused the change and supplied a readable reason.</summary>
    Refused,

    /// <summary>The host is confirmed not running.</summary>
    HostNotRunning,

    /// <summary>The host does not trust this Desktop build.</summary>
    HostNotTrusted,

    /// <summary>The reply was lost; the change must not be resent.</summary>
    LostReply,
}
