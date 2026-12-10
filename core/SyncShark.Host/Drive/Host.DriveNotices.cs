using SyncShark.Cli.Shared.Api;
using System.Collections.Concurrent;

namespace SyncShark.Host;

public sealed partial class Host
{
    private readonly ConcurrentQueue<FailedSaveRow> failedDriveSaves = new();
    internal void KeepDriveSave(FailedSaveRow save) { failedDriveSaves.Enqueue(save); Changed(); }
    internal FailedSaveRow[] FailedDriveSaves() => failedDriveSaves.ToArray();
}
