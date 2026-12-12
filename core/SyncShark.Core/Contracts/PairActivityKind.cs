namespace SyncShark.Core.Contracts;

/// <summary>Names the work currently being performed for a pair.</summary>
public enum PairActivityKind
{
    Starting,
    CheckRemote,
    ReadLocal,
    ReadBoth,
    Compare,
    ReadFile,
    Upload,
    Download,
    FinishUpload,
    CreateFolder,
    Move,
    Delete,
    FreeSpace,
    PlaceOnline,
    Apply,
    Record,
    WaitForObservations,
    WaitForDropbox,
    WaitForRetry,
    Idle
}
