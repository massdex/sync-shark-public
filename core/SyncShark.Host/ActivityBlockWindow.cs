namespace SyncShark.Host;

// The pager reads serially. A new pin may reuse bytes only from the same immutable prefix.
internal sealed class ActivityBlockWindow(EngineSettings settings) {
    private byte[] buffer=[];
    private long start,end;
    private ActivityIndex.Prefix? owner;

    internal void Bind(ActivityIndex.Prefix? prefix) {
        if(owner!=prefix) end=0;
        owner=prefix;
    }
    internal async ValueTask<ReadOnlyMemory<byte>> Read(long offset,int size,FileStream copy,CancellationToken ct) {
        long limit=offset+size;
        if(offset<start || limit>end) {
            end=0;
            if(buffer.Length<size) buffer=GC.AllocateUninitializedArray<byte>(Math.Max(size,checked(settings.LogReadBufferBytes*settings.StoragePageSize)));
            start=Math.Max(0,limit-buffer.Length);
            copy.Position=start;
            await copy.ReadExactlyAsync(buffer.AsMemory(0,(int)(limit-start)),ct);
            end=limit;
        }
        return buffer.AsMemory((int)(offset-start),size);
    }
}
