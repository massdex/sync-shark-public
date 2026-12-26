using System.Collections.Concurrent;

namespace SyncShark.Android.Tests;

/// <summary>Expose provider completion separately from the move reply and capture actual conditional delete outcomes.</summary>
internal sealed class MoveDeleteWriter(FakeDropbox account, bool holdReply) : IRemoteWriter
{
    internal TaskCompletionSource Moved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal string? Destination { private get; set; }
    internal volatile bool DeleteStarted;
    internal Action<string>? BeforeDelete { get; set; }
    internal ConcurrentQueue<(DeleteItem Item, Outcome Result)> Deletes { get; } = new();
    public int UploadBatchMaximum => account.UploadBatchMaximum;
    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> paths, CancellationToken ct) => account.CreateFoldersAsync(paths, ct);
    internal TaskCompletionSource? UploadRelease { get; init; }
    public async Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct)
    {
        // FakeDropbox copies directly; expose the in-flight source as the real provider does.
        if (UploadRelease != null) {
            var item = items.Single();
            item.File!.Start(Op.Upload, item.RemoteRelativePath!, total: item.Source.Size);
            using var transfer = PairActivitySlot.Show(new(PairActivityKind.Upload, Side.Local, Side.Remote,
                item.LocalRelativePath, item.RemoteRelativePath, items.Count, BytesDone: 0, BytesTotal: item.Source.Size));
            await UploadRelease.Task.WaitAsync(ct);
        }
        return await account.UploadAsync(items, ct);
    }

    public async Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct)
    {
        var results = await account.MoveAsync(items, ct);
        if (items is [var move] && move.ToPath == Destination && results is [{ Outcome: Outcome.Done }])
        {
            Moved.TrySetResult();
            if (holdReply) await Release.Task.WaitAsync(ct);
        }
        return results;
    }

    public async Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct)
    {
        DeleteStarted = true;
        var race = BeforeDelete;
        BeforeDelete = null;
        if (items.Count != 0) race?.Invoke(items[0].RemotePath);
        var results = await account.DeleteAsync(items, ct);
        for (int i = 0; i < items.Count; i++) Deletes.Enqueue((items[i], results[i].Outcome));
        return results;
    }
}
