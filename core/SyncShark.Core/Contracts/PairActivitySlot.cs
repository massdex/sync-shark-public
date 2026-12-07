namespace SyncShark.Core.Contracts;

/// <summary>Holds one pair's bounded live activity facts; callers synchronize access on the slot.</summary>
public sealed class PairActivitySlot
{
    public static AsyncLocal<PairActivitySlot?> Current { get; } = new();

    public PairActivityInfo? Phase { get; set; }
    public long LocalReadToken { get; set; }
    public long RemoteReadToken { get; set; }
    public PairActivityInfo? Operation { get; set; }
    public long OperationToken { get; set; }
    public long? BytesDone { get; set; }
    public PairActivityInfo? Wait { get; set; }
    public long WaitToken { get; set; }
}
