namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>One of the offline acceptance cases the running Desktop can select without a source edit.</summary>
public enum FakeHostScenario
{
    /// <summary>The connected sample host.</summary>
    Default,

    /// <summary>The host is confirmed absent.</summary>
    HostNotRunning,

    /// <summary>The host gives no answer.</summary>
    HostNoAnswer,

    /// <summary>The host does not trust this Desktop build.</summary>
    HostNotTrusted,

    /// <summary>The host cannot serve this Desktop version.</summary>
    Incompatible,

    /// <summary>The host signalled ready after refusing startup.</summary>
    StartupRefused,

    /// <summary>A pair is running an AutoSync and a Repair at once, with live AutoSync lines.</summary>
    LiveAutoSyncAndRepair,
}
