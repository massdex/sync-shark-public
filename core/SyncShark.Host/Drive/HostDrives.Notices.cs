using SyncShark.Core.Act;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;

internal sealed partial class HostDrives
{
#if !WINDOWS
    internal HostDrives(Host host) { }
#endif
#if WINDOWS
    internal FailedSaveRow[] FailedDriveSaves() => DriveImages.ReadFailedSaves(DriveImages.Root);
#else
    internal FailedSaveRow[] FailedDriveSaves() => [];
#endif
}
