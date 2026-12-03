using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>The one tray state derivation and its words and colours.</summary>
public sealed class TrayStateMapperTests
{
    [Fact]
    public void Needs_attention_outranks_working()
    {
        var status = MakeStatus(HostReachability.Ok, false, false,
            SyncState.Working, SyncState.NeedsAttention);

        Assert.Equal(TrayState.NeedsAttention, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void Working_is_blue()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.Working);

        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status, false));
        Assert.Equal("RunningBrush", TrayStateMapper.BrushKey(TrayState.Working));
    }

    [Fact]
    public void A_global_pause_is_paused()
    {
        var status = MakeStatus(HostReachability.Ok, true, false, SyncState.Working);

        Assert.Equal(TrayState.Paused, TrayStateMapper.Map(status, false));
        Assert.Equal("PausedBrush", TrayStateMapper.BrushKey(TrayState.Paused));
    }

    [Fact]
    public void Every_pair_off_is_off()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.Off, SyncState.Off);

        Assert.Equal(TrayState.Off, TrayStateMapper.Map(status, false));
    }

    [Fact]
    public void Otherwise_it_watches_without_a_tint()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.Watching);

        Assert.Equal(TrayState.Watching, TrayStateMapper.Map(status, false));
        Assert.Equal("MutedInkBrush", TrayStateMapper.BrushKey(TrayState.Watching));
    }

    [Theory]
    [InlineData(HostReachability.NotRunning)]
    [InlineData(HostReachability.NoAnswer)]
    [InlineData(HostReachability.NotTrusted)]
    [InlineData(HostReachability.VersionMismatch)]
    public void An_unreachable_host_is_red(HostReachability reachability)
    {
        var status = MakeStatus(reachability, false, false);

        Assert.Equal(TrayState.Unreachable, TrayStateMapper.Map(status, false));
        Assert.Equal("AttentionBrush", TrayStateMapper.BrushKey(TrayState.Unreachable));
    }

    [Fact]
    public void Starting_wins_over_every_other_state()
    {
        var status = MakeStatus(HostReachability.NotRunning, false, false);

        Assert.Equal(TrayState.Starting, TrayStateMapper.Map(status, true));
        Assert.Equal("Starting", TrayStateMapper.StateText(TrayState.Starting));
    }

    [Fact]
    public void A_startup_refusal_is_red()
    {
        var status = MakeStatus(HostReachability.Ok, false, true, SyncState.Watching);

        Assert.Equal(TrayState.Refused, TrayStateMapper.Map(status, false));
        Assert.Equal("AttentionBrush", TrayStateMapper.BrushKey(TrayState.Refused));
    }

    [Fact]
    public void The_state_words_match_the_design()
    {
        Assert.Equal("Working", TrayStateMapper.StateText(TrayState.Working));
        Assert.Equal("Needs attention", TrayStateMapper.StateText(TrayState.NeedsAttention));
        Assert.Equal("Paused", TrayStateMapper.StateText(TrayState.Paused));
        Assert.Equal("Off", TrayStateMapper.StateText(TrayState.Off));
        Assert.Equal("Watching", TrayStateMapper.StateText(TrayState.Watching));
        Assert.Equal("Unavailable", TrayStateMapper.StateText(TrayState.Unreachable));
    }

    private static HostStatusResult MakeStatus(HostReachability reachability, bool globalPaused,
        bool startupRefused, params SyncState[] states)
    {
        var pairs = states.Select((state, index) => new PairStatus(
            "pair-" + index,
            "Pair " + index,
            "acct",
            "Account",
            @"C:\Sample\Pair " + index,
            "/Pair " + index,
            FirstSyncRule.NewestWins,
            state != SyncState.Off,
            state,
            state == SyncState.Paused,
            state == SyncState.Paused ? PauseScope.Global : PauseScope.None,
            null,
            0,
            false,
            0,
            0)).ToArray();
        return new HostStatusResult(reachability, "fake-host", null, startupRefused, globalPaused,
            HostCompatibility.Compatible, null, pairs);
    }
}
