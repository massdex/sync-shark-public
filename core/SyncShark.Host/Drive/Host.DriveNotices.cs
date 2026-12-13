using SyncShark.Core.Act;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;

public sealed partial class Host
{
#if WINDOWS
    internal FailedSaveRow[] FailedDriveSaves() => DriveImages.ReadFailedSaves(DriveImages.Root);
#else
    internal FailedSaveRow[] FailedDriveSaves() => [];
#endif
}
