using System.Text.Json;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Reads a streamed Dropbox browse reply (a listing, search or change feed) as typed folder rows; callers apply the FolderPicker rule they need.</summary>
internal static class FolderRows
{
    /// <summary>Streams <paramref name="request"/> and hands each reply frame's rows to <paramref name="rows"/>; a frame that is not a row list fails the read.</summary>
    internal static Task<ApiResult> Stream<T>(this IStructuredHost host,T request,Action<FolderChild[]> rows,CancellationToken ct) =>
        host.StreamAsync(HostMethods.For<T>(),request,frame=>
        {
            rows(frame.Deserialize<FolderChild[]>(ApiWire.Json)??throw new InvalidDataException(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)));
            return Task.CompletedTask;
        },ct);
}
