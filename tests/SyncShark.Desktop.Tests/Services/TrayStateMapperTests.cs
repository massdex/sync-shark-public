using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>The one tray state derivation and its words and colours.</summary>
public sealed class TrayStateMapperTests
{
    // Shorthand for the pair facts each case seeds.
    private enum SyncState { Working, Watching, Paused, NeedsAttention }

    [Theory]
    [InlineData(global::SyncShark.Core.Contracts.PairActivityKind.Upload, TrayState.Working)]
    [InlineData(global::SyncShark.Core.Contracts.PairActivityKind.WaitForObservations, TrayState.Working)]
    [InlineData(global::SyncShark.Core.Contracts.PairActivityKind.WaitForDropbox, TrayState.Waiting)]
    [InlineData(global::SyncShark.Core.Contracts.PairActivityKind.WaitForRetry, TrayState.Waiting)]
    [InlineData(global::SyncShark.Core.Contracts.PairActivityKind.Idle, TrayState.Watching)]
    [InlineData(global::SyncShark.Core.Contracts.PairActivityKind.Starting, TrayState.Starting)]
    public void Live_activity_refines_the_coarse_idle_phase(global::SyncShark.Core.Contracts.PairActivityKind kind, TrayState expected)
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.Watching);
        Assert.Equal(expected, TrayStateMapper.Map(status with { Pairs = [status.Pairs[0] with { Activity = new(kind) }] }, false));
    }

    [Theory]
    [InlineData(false, TrayState.Waiting, "Waiting for Wi-Fi")]
    [InlineData(true, TrayState.Paused, "Paused")]
    public void Stopped_pair_shows_the_policy_reason_unless_paused(bool paused, TrayState expected, string text)
    {
        var pair = MakeStatus(HostReachability.Ok, paused, false, SyncState.Watching).Pairs[0] with { Running = false, HoldReason = "Waiting for Wi-Fi" };
        var state = PairStateMapper.Map([pair]);
        Assert.Equal(expected, state);
        Assert.Equal(text, PairStateMapper.StateText(state, pair));
    }

    /// <summary>The tray shows the first active operation ahead of open notices, but a failure takes priority.</summary>
    [Fact]
    public void Working_outranks_another_pairs_notices_but_not_failure()
    {
        var status = MakeStatus(HostReachability.Ok, false, false,
            SyncState.Working, SyncState.NeedsAttention);

        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status, false));
        var failed = status.Pairs[1] with { ProblemText = "Failed" };
        Assert.Equal(TrayState.NeedsAttention, TrayStateMapper.Map(status with { Pairs = [status.Pairs[0], failed] }, false));

        var upload = status.Pairs[0] with { Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.Upload) };
        var waiting = status.Pairs[1] with { Running = true, Notices = 0, Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.WaitForDropbox) };
        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status with { Pairs = [upload, waiting] }, false));
        Assert.Equal(TrayState.Waiting, TrayStateMapper.Map(status with { Pairs = [waiting, upload] }, false));
    }

    [Fact]
    public void Acting_is_working()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.Working);

        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void Every_pair_paused_is_paused()
    {
        var status = MakeStatus(HostReachability.Ok, true, false, SyncState.Working);

        Assert.Equal(TrayState.Paused, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void No_pairs_is_off()
    {
        var status = MakeStatus(HostReachability.Ok, false, false);

        Assert.Equal(TrayState.Off, TrayStateMapper.Map(status, false));
    }

    /// <summary>An idle pair with its watcher attached keeps the tray in the Watching state.</summary>
    [Fact]
    public void A_running_idle_pair_watches()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.Watching);

        Assert.Equal(TrayState.Watching, TrayStateMapper.Map(status, false));
    }

    /// <summary>Paused pairs do not prevent Watching, but a stopped or unattached active pair does.</summary>
    [Fact]
    public void Only_observed_unpaused_pairs_are_watching()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.Watching, SyncState.Paused, SyncState.Working);
        var watcher = status.Pairs[0];
        var stopped = watcher with { Running = false };
        Assert.Equal(TrayState.Watching, PairStateMapper.Map([watcher, status.Pairs[1]]));
        Assert.Equal(TrayState.Off, PairStateMapper.Map([stopped]));
        Assert.Equal("Off", PairStateMapper.StateText(PairStateMapper.Map([stopped]), stopped));
        Assert.Equal(TrayState.Off, PairStateMapper.Map([watcher with { ObservationAttached = false }]));
        Assert.Equal(TrayState.Off, PairStateMapper.Map([watcher with { ObservationAttached = null }]));
        Assert.Equal(TrayState.Off, PairStateMapper.Map([watcher, stopped]));
        Assert.Equal(TrayState.Unreachable, PairStateMapper.Map([watcher, stopped with { Notices = null }]));
        Assert.Equal(TrayState.Unreachable, PairStateMapper.Map([stopped, watcher with { Notices = null }]));
        Assert.Equal(TrayState.Unreachable, PairStateMapper.Map([stopped with { Notices = null }]));
        Assert.Equal(TrayState.Working, PairStateMapper.Map([stopped, status.Pairs[2]]));
        var state = TrayStateMapper.Map(status, false, [stopped]);
        Assert.Equal(TrayState.Off, state);
        Assert.Equal(StatusTone.Neutral, PairStateMapper.Tone(state));
        Assert.Equal("info", PairStateMapper.Glyph(state));
    }

    [Theory]
    [InlineData(HostReachability.NotRunning)]
    [InlineData(HostReachability.NoAnswer)]
    [InlineData(HostReachability.NotTrusted)]
    [InlineData(HostReachability.VersionMismatch)]
    public void An_unreachable_host_is_unavailable(HostReachability reachability)
    {
        var status = MakeStatus(reachability, false, false);

        Assert.Equal(TrayState.Unreachable, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void Starting_wins_over_every_other_state()
    {
        var status = MakeStatus(HostReachability.NotRunning, false, false);

        Assert.Equal(TrayState.Starting, TrayStateMapper.Map(status, true));
        Assert.Equal("Starting", PairStateMapper.StateText(TrayState.Starting));
    }

    [Fact]
    public void A_startup_refusal_is_red()
    {
        var status = MakeStatus(HostReachability.Ok, false, true, SyncState.Watching);

        Assert.Equal(TrayState.Refused, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void The_state_words_match_the_design()
    {
        Assert.Equal("Working", PairStateMapper.StateText(TrayState.Working));
        Assert.Equal("Needs attention", PairStateMapper.StateText(TrayState.NeedsAttention));
        Assert.Equal("Paused", PairStateMapper.StateText(TrayState.Paused));
        Assert.Equal("Off", PairStateMapper.StateText(TrayState.Off));
        Assert.Equal("Watching", PairStateMapper.StateText(TrayState.Watching));
        Assert.Equal("Unavailable", PairStateMapper.StateText(TrayState.Unreachable));
    }

    [Fact]
    public void Status_and_counts_use_only_the_displayed_pairs()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.NeedsAttention,
            SyncState.Working, SyncState.Watching, SyncState.Paused);
        var diskFull = status.Pairs[1] with { Phase = "DiskFull" };
        var unknown = status.Pairs[2] with { Notices = null };
        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status, false));
        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status, false, [status.Pairs[1]]));
        Assert.Equal(TrayState.NeedsAttention, TrayStateMapper.Map(status, false, [diskFull]));
        Assert.Equal(TrayState.Watching, TrayStateMapper.Map(status, false, [status.Pairs[2]]));
        Assert.Equal(TrayState.Paused, TrayStateMapper.Map(status, false, [status.Pairs[3]]));
        Assert.Equal(TrayState.Unreachable, TrayStateMapper.Map(status, false, [unknown]));
        Assert.Equal(TrayState.Off, TrayStateMapper.Map(status, false, []));
        Assert.Equal(1L, PairStateMapper.NoticeCount(status.Pairs));
        Assert.Equal(0L, PairStateMapper.NoticeCount([diskFull]));
        Assert.Null(PairStateMapper.NoticeCount([diskFull, unknown]));
        Assert.Null(PairStateMapper.NoticeCount([]));
        Assert.Equal("Waiting for disk space", PairStateMapper.StateText(TrayState.NeedsAttention, diskFull));
        Assert.Equal("Needs attention", PairStateMapper.StateText(TrayState.NeedsAttention, status.Pairs[0]));
        Assert.Equal("Working", PairStateMapper.StateText(TrayState.Working, diskFull));
    }

    private static StatusRead MakeStatus(HostReachability reachability, bool globalPaused,
        bool startupRefused, params SyncState[] states)
    {
        var pairs=states.Select((state,i)=>new PairInfo(new("pair-"+i,"Pair "+i,"C:/Pair","/Pair","dropbox","acct",new([],[],Paused:globalPaused || state==SyncState.Paused),null,null),state is SyncState.Working or SyncState.Watching,state==SyncState.Working?"Acting":"Idle",state==SyncState.NeedsAttention?1:0,null,ObservationAttached:state==SyncState.Watching)).ToArray();
        return new(new(reachability==HostReachability.Ok?"ok":"unavailable"),new("sample",ApiWire.Version,[],startupRefused?"refused":"ready",null,0),pairs);
    }
}
