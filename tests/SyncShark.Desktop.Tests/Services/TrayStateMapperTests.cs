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
        var status = MakeStatus(false, false, SyncState.Watching);
        Assert.Equal(expected, TrayStateMapper.Map(status with { Pairs = [status.Pairs[0] with { Activity = new(kind) }] }, false));
    }

    [Theory]
    [InlineData(false, TrayState.Waiting, "Waiting for Wi-Fi")]
    [InlineData(true, TrayState.Paused, "Paused")]
    public void Stopped_pair_shows_the_policy_reason_unless_paused(bool paused, TrayState expected, string text)
    {
        var pair = MakeStatus(paused, false, SyncState.Watching).Pairs[0] with { Running = false, HoldReason = "Waiting for Wi-Fi" };
        var state = PairStateMapper.Map([pair]);
        Assert.Equal(expected, state);
        Assert.Equal(text, PairStateMapper.StateText(state, pair));
    }

    /// <summary>Retry waits while its pair is paused.</summary>
    [Fact]
    public void Retry_waits_while_the_pair_is_paused()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account");
        Assert.True(PairStateMapper.CanRetry(pair));
        Assert.False(PairStateMapper.CanRetry(pair with { Definition = pair.Definition with { Rules = pair.Definition.Rules with { Paused = true } } }));
    }

    /// <summary>Retry waits while its pair waits for the network, not while the pair has stopped by itself.</summary>
    [Fact]
    public void Retry_waits_while_the_pair_waits_for_the_network()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account") with { Running = false };
        Assert.True(PairStateMapper.CanRetry(pair));
        Assert.False(PairStateMapper.CanRetry(pair with { HoldReason = "Waiting for Wi-Fi" }));
    }

    /// <summary>Retry waits after a restored drive, not after another fault of the pair.</summary>
    [Fact]
    public void Retry_waits_after_a_restored_drive()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account") with { Running = false };
        PairInfo Stopped(global::SyncShark.Core.Contracts.TextKey cause) => pair with { Definition = pair.Definition with { LastError = cause.ToString() } };
        Assert.True(PairStateMapper.CanRetry(Stopped(global::SyncShark.Core.Contracts.TextKey.PairNotSyncing)));
        Assert.False(PairStateMapper.CanRetry(Stopped(global::SyncShark.Core.Contracts.TextKey.FailDriveRestored)));
    }

    /// <summary>The tray shows the first active operation ahead of open notices, but a failure takes priority.</summary>
    [Fact]
    public void Working_outranks_another_pairs_notices_but_not_failure()
    {
        var status = MakeStatus(false, false,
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
        var status = MakeStatus(false, false, SyncState.Working);

        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void Every_pair_paused_is_paused()
    {
        var status = MakeStatus(true, false, SyncState.Working);

        Assert.Equal(TrayState.Paused, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void No_pairs_is_off()
    {
        var status = MakeStatus(false, false);

        Assert.Equal(TrayState.Off, TrayStateMapper.Map(status, false));
    }

    /// <summary>An idle pair with its watcher attached keeps the tray in the Watching state.</summary>
    [Fact]
    public void A_running_idle_pair_watches()
    {
        var status = MakeStatus(false, false, SyncState.Watching);

        Assert.Equal(TrayState.Watching, TrayStateMapper.Map(status, false));
    }

    /// <summary>Paused pairs do not prevent Watching, but a stopped or unattached active pair does.</summary>
    [Fact]
    public void Only_observed_unpaused_pairs_are_watching()
    {
        var status = MakeStatus(false, false, SyncState.Watching, SyncState.Paused, SyncState.Working);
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

    /// <summary>Each reply the client gives for a host it cannot use, with a pair that would otherwise show as watching.</summary>
    [Theory]
    [InlineData(ApiResult.NotRunning, ApiWire.Version)]
    [InlineData(ApiResult.Unknown, ApiWire.Version)]
    [InlineData(ApiResult.NotTrusted, ApiWire.Version)]
    [InlineData(ApiResult.Unsupported, ApiWire.Version)]
    [InlineData(ApiResult.Ok, ApiWire.Version + 1)]
    public void An_unusable_host_is_unavailable(string reply, int version)
    {
        var status = MakeStatus(false, false, SyncState.Watching);
        status = status with { Reply = new(reply), Host = reply == ApiResult.Ok ? status.Host! with { Version = version } : null };

        Assert.Equal(TrayState.Unreachable, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void Starting_wins_over_every_other_state()
    {
        var status = MakeStatus(false, false) with { Reply = new(ApiResult.NotRunning), Host = null };

        Assert.Equal(TrayState.Starting, TrayStateMapper.Map(status, true));
        Assert.Equal("Starting", PairStateMapper.StateText(TrayState.Starting));
    }

    [Fact]
    public void A_startup_refusal_is_red()
    {
        var status = MakeStatus(false, true, SyncState.Watching);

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
        var status = MakeStatus(false, false, SyncState.NeedsAttention,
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
        Assert.Equal("Notices", PairStateMapper.StateText(TrayState.NeedsAttention, status.Pairs[0]));
        Assert.Equal("Needs attention", PairStateMapper.StateText(TrayState.NeedsAttention, status.Pairs[0] with { ProblemText = "Failed" }));
        Assert.Equal("Working", PairStateMapper.StateText(TrayState.Working, diskFull));
    }

    /// <summary>One word for a pair everywhere: at rest whether it is up to date, at work that it works, and a fault before its notices.</summary>
    [Fact]
    public void One_word_for_each_pair()
    {
        var rest = MakeStatus(false, false, SyncState.Watching).Pairs[0];
        var checking = rest with { Definition = rest.Definition with { Rules = rest.Definition.Rules with { FirstSyncs = [new("", global::SyncShark.Core.Contracts.FirstRunPolicy.NewestWins, global::SyncShark.Core.Contracts.OneSidePolicy.RespectDeletes)] } } };
        Assert.Equal(new[] { "Idle: up to date", "Watching for changes", "Working", "Notices", "Needs attention", "Waiting for disk space", "Paused", "Waiting for Wi-Fi", "Unavailable", "Off" },
            new[] { rest, checking, rest with { Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.Upload), Notices = 1 }, rest with { Notices = 2 },
                rest with { Notices = 2, ProblemText = "Failed" }, rest with { Phase = "DiskFull" }, MakeStatus(true, false, SyncState.Paused).Pairs[0],
                rest with { Running = false, HoldReason = "Waiting for Wi-Fi" }, rest with { Notices = null }, rest with { Running = false } }.Select(PairStateMapper.Word));
    }

    private static StatusRead MakeStatus(bool globalPaused, bool startupRefused, params SyncState[] states)
    {
        var pairs = states.Select((state, i) => new PairInfo(
            new("pair-" + i, "Pair " + i, "C:/Pair", "/Pair", "dropbox", "acct", new([], [], Paused: globalPaused || state == SyncState.Paused), null, null),
            state is SyncState.Working or SyncState.Watching, state == SyncState.Working ? "Acting" : "Idle", state == SyncState.NeedsAttention ? 1 : 0, null,
            ObservationAttached: state == SyncState.Watching)).ToArray();
        return new(new(ApiResult.Ok),new("sample",ApiWire.Version,[],startupRefused?"refused":"ready",null,0),pairs);
    }
}
