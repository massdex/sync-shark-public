using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;

public sealed partial class Host
{
#if WINDOWS
    internal FailedSaveRow[] FailedDriveSaves() => FailedImage.Read(SyncShark.Core.Act.DriveImages.Root);
#else
    internal FailedSaveRow[] FailedDriveSaves() => [];
#endif
}
