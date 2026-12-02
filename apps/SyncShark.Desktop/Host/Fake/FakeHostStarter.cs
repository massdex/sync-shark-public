using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Host start and its ready, ready-but-refused, failed and untrusted answers.</summary>
internal sealed class FakeHostStarter
{
    private readonly FakeHostState _state;
    private readonly FakeHostSignals _signals;

    internal FakeHostStarter(FakeHostState state, FakeHostSignals signals)
    {
        _state = state;
        _signals = signals;
    }

    internal Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        HostStartResult result;
        var changed = false;
        lock (_state.Gate)
        {
            if (_state.ScriptedStart is not null)
            {
                result = _state.ScriptedStart;
                _state.ScriptedStart = null;
                return Task.FromResult(result);
            }

            switch (_state.Reachability)
            {
                case HostReachability.NoAnswer:
                    return Task.FromResult(new HostStartResult(HostStartStatus.Failed,
                        FakeHostText.HostDidNotAnswer));
                case HostReachability.NotTrusted:
                    return Task.FromResult(new HostStartResult(HostStartStatus.NotTrusted,
                        FakeHostText.NotTrusted));
                case HostReachability.VersionMismatch:
                    return Task.FromResult(new HostStartResult(HostStartStatus.Incompatible,
                        _state.CompatibilityMessage));
            }

            _state.Reachability = HostReachability.Ok;
            changed = true;
            result = _state.StartupRefused
                ? new HostStartResult(HostStartStatus.ReadyButRefused, _state.StartupNotice)
                : new HostStartResult(HostStartStatus.Ready, null);
        }

        if (changed)
        {
            _signals.RaiseChanged();
        }

        return Task.FromResult(result);
    }
}
