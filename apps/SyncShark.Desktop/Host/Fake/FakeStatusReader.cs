using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Status, accounts, edit state and notices: the fake host's read-only projections.</summary>
internal sealed class FakeStatusReader
{
    private readonly FakeHostState _state;

    internal FakeStatusReader(FakeHostState state)
    {
        _state = state;
    }

    internal Task<HostStatusResult> GetStatusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var pairs = _state.Reachability == HostReachability.Ok
                ? _state.Pairs.Select(pair => pair.ToStatus()).ToArray()
                : Array.Empty<PairStatus>();
            var status = new HostStatusResult(_state.Reachability, "fake-host", _state.StartupNotice,
                _state.StartupRefused, _state.GlobalPaused, _state.Compatibility,
                _state.CompatibilityMessage, pairs)
            {
                CurrentRunId = _state.Runs.Values.Where(run => run.IsLive).MinBy(run => run.StartedAt)?.RunId,
            };
            return Task.FromResult(status);
        }
    }

}
