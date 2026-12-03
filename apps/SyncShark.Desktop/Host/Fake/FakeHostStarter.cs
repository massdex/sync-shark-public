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

            var reply = _commands.Execute("host start");
            result = new HostStartResult(reply.State switch
            {
                ReplyState.Lost => HostStartStatus.Uncertain,
                ReplyState.Refused => HostStartStatus.ReadyButRefused,
                _ when reply.Succeeded => HostStartStatus.Ready,
                _ => HostStartStatus.Failed,
            }, reply.Succeeded ? null : reply.Stderr.Length != 0 ? reply.Stderr : reply.Stdout);
        }

        return Task.FromResult(result);
    }
}
