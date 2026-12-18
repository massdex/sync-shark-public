using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Host start and its ready, ready-but-refused, failed and untrusted answers.</summary>
internal sealed class FakeHostStarter
{
    private readonly FakeHostState _state;
    private readonly ReleasedCommandHost _commands;

    internal FakeHostStarter(FakeHostState state, ReleasedCommandHost commands)
    {
        _state = state;
        _commands = commands;
    }

    internal Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        HostStartResult result;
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

            _commands.Present=true;
            result=new HostStartResult(_state.StartupRefused?HostStartStatus.ReadyButRefused:HostStartStatus.Ready,_state.StartupNotice);
        }

        return Task.FromResult(result);
    }
}
