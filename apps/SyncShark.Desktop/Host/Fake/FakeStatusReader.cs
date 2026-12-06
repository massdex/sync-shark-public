using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Status, accounts, edit state and notices: the fake host's read-only projections.</summary>
internal sealed class FakeStatusReader
{
    private readonly ReleasedCommandHost _commands;
    private readonly FakeHostState _state;

    internal FakeStatusReader(FakeHostState state, ReleasedCommandHost commands)
    {
        _state = state; _commands=commands;
    }

    internal Task<StatusRead> GetStatusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var status=_state.Reachability switch {HostReachability.Ok=>ApiResult.Ok,HostReachability.NotRunning=>ApiResult.NotRunning,HostReachability.NotTrusted=>ApiResult.NotTrusted,HostReachability.VersionMismatch=>ApiResult.Unsupported,_=>ApiResult.Unknown};
            HostInfo? host=status==ApiResult.Ok?new("fake-host",_state.Compatibility==HostCompatibility.Compatible?ApiWire.Version:0,[],_state.StartupRefused?ApiResult.Refused:HostInfo.Ready,_state.CompatibilityMessage??_state.StartupNotice,0):null;
            PairInfo Pair(PairInfo pair) {
                var members=_state.Runs.Values.Where(x=>x.PairId==pair.Definition.Id);
                var runs=members.Where(x=>x.Kind!=RunKind.AutoSync);
                RepairSpan? Span(FakeRunState? run)=>run==null?null:new(run.RunId,0,run.IsLive?null:run.Lines.Count(),run.EndedAt,run.IsLive?null:run.Outcome==RunOutcome.Completed,run.StartedAt);
                var sample=_state.FindPair(pair.Definition.Id);
                return pair with { CurrentLog=members.Where(x=>x.IsLive).MinBy(x=>x.StartedAt)?.RunId, Phase=sample?.State==SyncState.Working?"Acting":"Idle", RunningFull=Span(runs.FirstOrDefault(x=>x.IsLive)), LastEndedFull=Span(runs.Where(x=>!x.IsLive).MaxBy(x=>x.EndedAt)),HistoryReadable=true };
            }
            return Task.FromResult<StatusRead>((new(status,host),host,host?.State==HostInfo.Ready?_commands.Pairs.Select(Pair).ToArray():[]));
        }
    }
}
