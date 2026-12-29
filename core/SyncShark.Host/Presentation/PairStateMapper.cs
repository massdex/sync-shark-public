using SyncShark.Cli.Shared.Api;
using K = SyncShark.Core.Contracts.PairActivityKind;
using PairPhase = SyncShark.Core.Contracts.PairPhase;

namespace SyncShark.Host.Presentation;

/// <summary>Classifies pairs into the one status every client shows, with its word and glyph keys.</summary>
public static class PairStateMapper
{
    /// <summary>Derives the status of the supplied pairs once the host is known to be usable.</summary>
    public static TrayState Map(IReadOnlyList<PairInfo> pairs)
    {
        // A full disk stops the pair until the user frees space: it needs the user, it is not a Dropbox wait.
        if (pairs.Any(p => p.ProblemText != null || p.Definition.LastError != null || p.Phase == nameof(PairPhase.DiskFull)))
            return TrayState.NeedsAttention;
        if (pairs.Count == 0) return TrayState.Off;
        // Home shows the first live operation in picker order. Open notices take over when work stops.
        foreach (var pair in pairs)
            if (pair.Running && !pair.Definition.Rules.Paused && pair.Activity is { Kind: not K.Idle } activity)
                return ActivityState(activity.Kind);
        if (pairs.Any(p => p.Running && !p.Definition.Rules.Paused && p.Activity == null && p.Phase is not (null or nameof(PairPhase.Idle)))) return TrayState.Working;
        if (pairs.Any(p => p.Notices > 0)) return TrayState.NeedsAttention;
        if (AllPaused(pairs)) return TrayState.Paused;
        if (pairs.Any(p => !p.Running && !p.Definition.Rules.Paused && p.HoldReason != null)) return TrayState.Waiting;
        if (pairs.Any(p => p.Notices == null)) return TrayState.Unreachable;
        return pairs.All(Watched) ? TrayState.Watching : TrayState.Off;
    }

    /// <summary>Only an idle Repair action can start a scan; a live user scan offers Cancel instead.</summary>
    public static bool CanStartRepair(PairInfo pair) => !pair.CanCancelRepair && pair.Phase != PairPhase.Repairing.ToString() && pair.Activity?.RepairFolder == null;

    /// <summary>Retry waits while its pair is paused, held for the network or stopped by a restored drive; a pair stopped by another fault is started by it.</summary>
    public static bool CanRetry(PairInfo pair) => pair.RetryRefusal() == null;

    /// <summary>Whether a pair allows green: paused, or its runner is up with its watcher attached; a stopped runner or detached watcher is not watching.</summary>
    public static bool Watched(PairInfo pair) => pair.Definition.Rules.Paused || pair.Running && pair.ObservationAttached == true;

    /// <summary>Whether there is at least one pair and every one is paused.</summary>
    public static bool AllPaused(IReadOnlyCollection<PairInfo> pairs) => pairs.Count != 0 && pairs.All(p => p.Definition.Rules.Paused);

    /// <summary>The status one observed operation shows.</summary>
    public static TrayState ActivityState(K kind) => kind switch {
        K.Idle => TrayState.Watching, K.Starting => TrayState.Starting,
        K.WaitForRetry or K.WaitForDropbox => TrayState.Waiting,
        _ => TrayState.Working
    };

    /// <summary>The scope's total is unknown unless the host supplied every count, and when no number here can hold it, as another device's report can claim.</summary>
    public static long? NoticeCount(IReadOnlyCollection<PairInfo> pairs)
    {
        if (pairs.Count == 0 || pairs.Any(p => p.Notices == null)) return null;
        var sum = pairs.Sum(p => (decimal)p.Notices!.Value);
        return sum > long.MaxValue ? null : (long)sum;
    }

    /// <summary>Whether a pair's row shows its activity card: a paused, failed or disk-full pair shows its state word instead.</summary>
    public static bool ShowsActivity(PairInfo pair) =>
        !pair.Definition.Rules.Paused && pair.Definition.LastError == null && pair.ProblemText == null && pair.Phase != nameof(PairPhase.DiskFull);

    /// <summary>The state word shown in the tooltip and menu.</summary>
    public static string StateText(TrayState state)
    {
        return state switch
        {
            TrayState.Updating => ClientText.Get(ClientKey.UpdateInProgress),
            TrayState.Waiting => ClientText.Get(ClientKey.ActivityWaitTitle),
            TrayState.Working => ClientText.Get(ClientKey.Working),
            TrayState.NeedsAttention => ClientText.Get(ClientKey.NeedsAttention),
            TrayState.Paused => ClientText.Get(ClientKey.PausedState),
            TrayState.Off => ClientText.Get(ClientKey.Off),
            TrayState.Starting => ClientText.Get(ClientKey.Starting),
            TrayState.Unreachable => ClientText.Get(ClientKey.Unavailable),
            TrayState.Refused => ClientText.Get(ClientKey.StartupRefused),
            _ => ClientText.Get(ClientKey.Watching),
        };
    }

    /// <summary>The one status word of a pair on Home and in every list of pairs: its state, and at rest whether it is up to date.</summary>
    public static string Word(PairInfo pair) => Map([pair]) switch
    {
        TrayState.Watching => ClientText.Get(pair.Notices == 0 && pair.Definition.FirstSyncDone ? ClientKey.HomeIdle : ClientKey.HomeWatching),
        var state => StateText(state, pair),
    };

    /// <summary>The state word for one pair, including its hold or disk-full reason. A pair without a fault is red for its open notices and says so.</summary>
    public static string StateText(TrayState state, PairInfo? pair) =>
        state switch {
            TrayState.Waiting when pair is { Running: false, HoldReason: {} reason } => reason,
            TrayState.NeedsAttention when pair?.Phase == nameof(PairPhase.DiskFull) => ClientText.Get(ClientKey.WaitingForDiskSpace),
            TrayState.NeedsAttention when pair is { ProblemText: null, Definition.LastError: null, Notices: > 0 } => ClientText.Get(ClientKey.Notices),
            _ => StateText(state)
        };

    /// <summary>The glyph key of a status mark; each client draws the glyph itself.</summary>
    public static string Glyph(TrayState state) => Glyphs.GetValueOrDefault(state, "info");

    /// <summary>The tone of a status mark; each client maps it to its own palette.</summary>
    public static StatusTone Tone(TrayState state) => state switch
    {
        TrayState.Watching => StatusTone.Good,
        TrayState.Working => StatusTone.Working,
        TrayState.Waiting => StatusTone.Waiting,
        TrayState.NeedsAttention or TrayState.Refused or TrayState.Unreachable => StatusTone.Attention,
        _ => StatusTone.Neutral,
    };

    internal static readonly IReadOnlyDictionary<TrayState, string> Glyphs = new Dictionary<TrayState, string>
    {
        [TrayState.Watching] = "check",
        [TrayState.Working] = "sync", [TrayState.Starting] = "sync", [TrayState.Updating] = "sync",
        [TrayState.Waiting] = "history",
        [TrayState.NeedsAttention] = "attention", [TrayState.Refused] = "attention", [TrayState.Unreachable] = "attention",
        [TrayState.Paused] = "pause", [TrayState.Off] = "info",
    };
}
