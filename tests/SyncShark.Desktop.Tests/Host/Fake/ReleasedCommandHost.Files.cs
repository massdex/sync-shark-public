using System.Text.Json;

namespace Massdex.SyncShark.Desktop.Host.Fake;

public sealed partial class ReleasedCommandHost
{
    private static FolderChild[] SampleChildren(string path) => path switch
    {
        "" => [new(FakeStrings.Get("SampleDocumentsFolder"), true), new(FakeStrings.Get("SamplePhotosFolder"), true)],
        _ when path == FakeStrings.Get("SampleDocumentsFolder") => [new(FakeStrings.Get("SampleNotesFile"), false)],
        _ when path == FakeStrings.Get("SamplePhotosFolder") => [new(FakeStrings.Get("SampleImageFile"), false, Thumbnail: true)],
        _ => [],
    };

    /// <summary>Streams the sample folders, search hits, thumbnails or history the request asks for.</summary>
    public async Task<ApiResult> StreamAsync<T>(string method, T input, Func<JsonElement, Task> output, CancellationToken ct)
    {
        if (input is ActivityRequest request && method == HostMethods.For<ActivityRequest>())
        {
            Task Progress(object? value) => output(JsonSerializer.SerializeToElement(value, ApiWire.Json));
            return await Call(method, (request, (Func<object?, Task>)Progress), ct);
        }

        ct.ThrowIfCancellationRequested();
        if (state.NotServing() is { } refused) return refused;
        if (input is FolderChanges) await Task.Delay(Timeout.Infinite, ct);
        if (input is FolderChildren { Account: null }) return await Call(method, input, ct);
        if (input is ItemThumbnails thumbnails && method == HostMethods.For<ItemThumbnails>())
        {
            foreach (var path in thumbnails.Paths)
            {
                ct.ThrowIfCancellationRequested();
                await output(JsonSerializer.SerializeToElement(new Thumbnail(path, null), ApiWire.Json));
            }

            return new(ApiResult.Ok);
        }

        FolderChild[] rows;
        if (input is FolderChildren { Account: { } id } folder && accounts.ContainsKey(id)) rows = SampleChildren(folder.Path);
        else if (input is ItemSearch search && accounts.ContainsKey(search.Account)) rows = Found(search);
        else return new(ApiResult.Absent);
        if (rows.Length != 0) await output(JsonSerializer.SerializeToElement(rows, ApiWire.Json));
        return new(ApiResult.Ok, new FolderCursor("fixture"));
    }

    private static FolderChild[] Found(ItemSearch search)
    {
        var folders = search.Path.Length == 0 ? new[] { "" }.Concat(SampleChildren("").Select(r => r.Name)) : [search.Path];
        return folders.SelectMany(path => SampleChildren(path)
            .Where(r => r.Name.Contains(search.Query, StringComparison.CurrentCultureIgnoreCase))
            .Select(r => r with { Folder = path })).ToArray();
    }
}
