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
            var unreachable=_state.Unreachable();
            HostInfo? host=unreachable==null?new("fake-host",_state.Compatibility==HostCompatibility.Compatible?ApiWire.Version:0,[..HostMethods.Required],_state.StartupRefused?ApiResult.Refused:HostInfo.Ready,_state.CompatibilityMessage??_state.StartupNotice,0):null;
            return Task.FromResult<StatusRead>(new(unreachable??new(ApiResult.Ok,host),host,host?.State==HostInfo.Ready?_commands.Pairs.ToArray():[]));
        }
    }
}
