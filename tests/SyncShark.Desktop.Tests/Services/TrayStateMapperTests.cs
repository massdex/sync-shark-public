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
    public void Every_pair_paused_is_paused()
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

    [Fact]
    public void Status_and_counts_use_only_the_displayed_pairs()
    {
        var status = MakeStatus(HostReachability.Ok, false, false, SyncState.NeedsAttention,
            SyncState.Working, SyncState.Watching, SyncState.Off);
        var waiting = status.Pairs[1] with { Phase = "DiskFull" };
        var unknown = status.Pairs[2] with { Notices = null };
        Assert.Equal(TrayState.NeedsAttention, TrayStateMapper.Map(status, false));
        Assert.Equal(TrayState.Working, TrayStateMapper.Map(status, false, [status.Pairs[1]]));
        Assert.Equal(TrayState.Waiting, TrayStateMapper.Map(status, false, [waiting]));
        Assert.Equal(TrayState.Watching, TrayStateMapper.Map(status, false, [status.Pairs[2]]));
        Assert.Equal(TrayState.Off, TrayStateMapper.Map(status, false, [status.Pairs[3]]));
        Assert.Equal(TrayState.Unreachable, TrayStateMapper.Map(status, false, [unknown]));
        Assert.Equal(TrayState.Unreachable, TrayStateMapper.Map(status, false, []));
        Assert.Equal(1L, TrayStateMapper.NoticeCount(status.Pairs));
        Assert.Equal(0L, TrayStateMapper.NoticeCount([waiting]));
        Assert.Null(TrayStateMapper.NoticeCount([waiting, unknown]));
        Assert.Null(TrayStateMapper.NoticeCount([]));
    }

    private static StatusRead MakeStatus(HostReachability reachability, bool globalPaused,
        bool startupRefused, params SyncState[] states)
    {
        var pairs=states.Select((state,i)=>new PairInfo(new("pair-"+i,"Pair "+i,state!=SyncState.Off,"C:/Pair","/Pair","dropbox","acct",new([],[],Paused:globalPaused),default,false,null,null),state==SyncState.Working,state==SyncState.Working?"Acting":"Idle",state==SyncState.NeedsAttention?1:0,null)).ToArray();
        return (new(reachability==HostReachability.Ok?"ok":"unavailable"),new("sample",ApiWire.Version,[],startupRefused?"refused":"ready",null,0),pairs);
    }
}
