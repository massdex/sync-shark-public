namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Host start and its ready and failed answers, the ones the real start gives.</summary>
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
            if (_state.Reachability is HostReachability.NoAnswer or HostReachability.NotTrusted or HostReachability.VersionMismatch)
                return Task.FromResult(new HostStartResult(HostStartStatus.Failed, null));

            _commands.Present = true;
            result = new HostStartResult(HostStartStatus.Ready, null);
        }

        return Task.FromResult(result);
    }
}
