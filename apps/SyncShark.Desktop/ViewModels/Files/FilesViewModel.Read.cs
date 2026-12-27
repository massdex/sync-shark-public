using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel
{
    private CancellationTokenSource? active;
    private bool visible, complete;
    private string? cursor, status;

    public string? Status
    {
        get => status;
        private set
        {
            SetProperty(ref status, value);
            OnPropertyChanged(nameof(Reading));
            OnPropertyChanged(nameof(Empty));
        }
    }

    public bool NeedsConnection => All && !accounts.FileAccounts.Any() && !accounts.Reading && accounts.ReadFailure == null;
    public bool Reading => Status != null;
    public string? Empty => Rows.Count > 0 ? null
        : Status ?? (HasError || All ? null : Searching ? ClientText.Format(ClientKey.FilesNoResults, query) : ClientText.Get(ClientKey.FilesEmpty));
    internal bool Visible => visible;

    /// <summary>Whether the last read stopped before it was done, which Retry reads again; any other failure has nothing to read again.</summary>
    public bool ReadFailed => active == null && !(complete && (Searching || string.IsNullOrEmpty(cursor)));

    internal void SetVisible(bool value)
    {
        if (!SetProperty(ref visible, value, nameof(Visible))) return;
        if (!value) ClearMedia();
        Restart(resume: true);
    }

    internal void AccountsChanged()
    {
        if (All && visible) Restart(false);
    }

    // The user's F5; what the page reads by itself calls Restart.
    internal void Reload()
    {
        Pressed(ClientKey.Refresh.ToString());
        Restart(false);
    }

    // A folder brings an action's changes in by itself, a hidden one when it is shown again; a search, also a running one, and a folder whose feed has ended do not.
    internal void ShowChanges()
    {
        if (Searching || visible && active == null) Restart(false);
    }

    private void Restart(bool resume)
    {
        if (visible && ReadFailed) ClearError();
        active?.Cancel();
        active = null;
        complete &= resume;
        if (!visible) return;
        var source = new CancellationTokenSource();
        active = source;
        OnPropertyChanged(nameof(ReadFailed));
        _ = Read(source);
    }

    // One loop decides after each answer whether to list, follow the folder's changes or stop, and leaves its slot in one place.
    private async Task Read(CancellationTokenSource source)
    {
        var ct = source.Token;
        try
        {
            if (All)
            {
                ListAccounts();
                return;
            }
            while (!ct.IsCancellationRequested)
            {
                if (!complete)
                {
                    var reply = await ListRows(ct);
                    if (ct.IsCancellationRequested) return;
                    if (reply.Status == ApiResult.Absent)
                    {
                        if (scope.Length == 0 && !All) Visit(new("", ""));
                        else
                        {
                            Status = null;
                            ErrorMessage = HostOutcomeText.Display(reply);
                            await accounts.LoadAccounts();
                        }
                        return;
                    }
                    if (!reply.IsOk())
                    {
                        Status = null;
                        var failure = reply.Status != ApiResult.Partial ? ClientKey.FilesFailure : Searching ? ClientKey.FilesPartialSearch : ClientKey.FilesPartial;
                        ErrorMessage = ClientText.Format(failure, HostOutcomeText.Display(reply));
                        return;
                    }
                    Status = null;
                    complete = true;
                    cursor = ApiExchange.Optional<FolderCursor>(reply)?.Cursor;
                }
                if (Searching || string.IsNullOrEmpty(cursor) || !await ReadChanges(cursor, ct)) return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested)
            {
                Status = null;
                ErrorMessage = ClientText.Format(ClientKey.FilesFailure, Report(ex));
            }
        }
        finally
        {
            if (active == source) active = null;
            OnPropertyChanged(nameof(ReadFailed));
            source.Dispose();
        }
    }

    // Shows the rows as they arrive; a complete answer without any row empties the list.
    private async Task<ApiResult> ListRows(CancellationToken ct)
    {
        complete = false;
        cursor = null;
        ClearError();
        Status = Searching ? ClientText.Get(ClientKey.FilesSearching) : ClientText.Format(ClientKey.FilesReading, Label(Current));
        bool first = true;
        void Output(FolderChild[] values)
        {
            if (ct.IsCancellationRequested) return;
            if (first) rows.Clear();
            if (!rows.Merge(FolderPicker.Listable(values).Select(v => new FilesRow(v, Current.Path))) && !first) return;
            first = false;
            Publish();
            Status = ClientText.Format(ClientKey.FilesSoFar, Rows.Count);
        }
        var reply = Searching
            ? await host.Stream(FolderPicker.Search(Current.Account, Current.Path, query), Output, ct)
            : await host.Stream(new FolderChildren(null, null, Current.Path, true, Current.Account, ShowDeleted ? true : null), Output, ct);
        if (!ct.IsCancellationRequested && reply.IsOk() && first)
        {
            rows.Clear();
            Publish();
        }
        return reply;
    }

    // Applies one answer of the folder's feed; false ends the reading. A feed that was reset lists the folder again.
    private async Task<bool> ReadChanges(string from, CancellationToken ct)
    {
        var changes = await host.Stream(new FolderChanges(Current.Account, from), items =>
        {
            if (ct.IsCancellationRequested) return;
            foreach (var item in FolderPicker.Listable(items)) rows.Change(new(item, Current.Path), ShowDeleted);
            Publish();
        }, ct);
        if (ct.IsCancellationRequested) return false;
        if (changes.Status == ApiResult.Stale)
        {
            complete = false;
            return true;
        }
        if (!changes.IsOk())
        {
            ErrorMessage = ClientText.Format(ClientKey.FilesFailure, HostOutcomeText.Display(changes));
            return false;
        }
        var next = ApiExchange.Optional<FolderCursor>(changes) ?? throw new InvalidDataException(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed));
        cursor = next.Cursor;
        if (next.Backoff is > 0) await Task.Delay(TimeSpan.FromSeconds(next.Backoff.Value), ct);
        return true;
    }

    private void ListAccounts()
    {
        rows.Clear();
        rows.Merge(accounts.FileAccounts.Select(r => new FilesRow(new(r.Facts == null ? ClientText.Get(ClientKey.Unavailable) : AccountName.Label(accounts.Names, r.Id), true), "", r)));
        Publish();
        Status = accounts.Reading ? ClientText.Format(ClientKey.FilesReading, Label(Current)) : null;
        ErrorMessage = accounts.ReadFailure;
        OnPropertyChanged(nameof(NeedsConnection));
    }

    /// <summary>The thumbnails of one batch by the path the host echoes, once the whole batch has succeeded.</summary>
    internal async Task<IReadOnlyDictionary<string, Thumbnail>> Thumbnails(string[] paths, ThumbnailSize size, CancellationToken ct)
    {
        if (paths.Length == 0) return new Dictionary<string, Thumbnail>();
        var request = new ItemThumbnails(Current.Account, paths.Distinct(StringComparer.Ordinal).ToArray(), size);
        var staged = new Dictionary<string, Thumbnail>(StringComparer.Ordinal);
        var reply = await host.StreamAsync(HostMethods.For<ItemThumbnails>(), request, frame =>
        {
            var row = frame.Deserialize<Thumbnail>(ApiExchange.Reply) ?? throw new InvalidDataException(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed));
            staged[row.Path] = row;
            return Task.CompletedTask;
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
        return staged;
    }
}
