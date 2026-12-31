namespace SyncShark.Core.Tests.Host;

/// <summary>Account files that offer only the user's home space, through the reader and writer of a fake account; without them, not even that.</summary>
internal class HomeSpace(IRemoteReader? reader = null, IRemoteWriter? writer = null, int? deleteMaximum = null) : IAccountFiles
{
    public (IRemoteReader Reader, IRemoteWriter Writer) ForHome() => (reader ?? throw new NotSupportedException(), writer ?? throw new NotSupportedException());
    public int DeleteMaximum => deleteMaximum ?? throw new NotSupportedException();
    public int RelocateMaximum(bool copy) => throw new NotSupportedException();
    public string? DestinationNamespace(string path, string id) => throw new NotSupportedException();
    public virtual Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves, bool copy, CancellationToken ct, Func<CancellationToken, Task<bool>>? confirm = null) => throw new NotSupportedException();
    public Task<(string? Link, WriteResult? Failure)> Link(string path, CancellationToken ct) => throw new NotSupportedException();
    public Task<RevisionList> Revisions(string path, CancellationToken ct) => throw new NotSupportedException();
    public Task<WriteResult> Restore(string path, string? rev, CancellationToken ct) => throw new NotSupportedException();
    public Task<(Stream Body, long? Size)> Content(string path, bool zip, CancellationToken ct) => throw new NotSupportedException();
    public Task<string> VideoLink(string path, CancellationToken ct) => throw new NotSupportedException();
}
