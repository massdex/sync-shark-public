using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Answers for the activity of the account's other devices.</summary>
public sealed partial class HostApi
{
    private DeviceHistory devices = null!;

    private void BindDevices(AccountBrowser browser)
    {
        devices = new(host,commands,browser);
        dispatch.Bind<DeviceList>(nameof(DeviceList), devices.List);
        dispatch.BindProgress<DeviceFollow>(nameof(DeviceFollow), devices.Follow);
        var own = new ActivityReads(host);
        // Another device's page is never answered with the rows of this one.
        dispatch.BindProgress<ActivityRequest>(nameof(ActivityRequest), (p,progress,ct) => p.Device == null ? own.Read(p,progress,ct) : devices.Read(p,ct));
    }
}
