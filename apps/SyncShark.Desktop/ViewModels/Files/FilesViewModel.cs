using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using SyncShark.Cli.Shared;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>The Files page: where it is, what it lists and what is selected.</summary>
public sealed partial class FilesViewModel : ViewModelBase
{
    private readonly List<Location> history = [new("", "")];
    private int position;
    private readonly FilesRows rows = new();
    internal readonly IStructuredHost host;
    private readonly ConnectionsViewModel accounts;
    internal readonly IExternalActions external;
    private string scope = "", search = "", query = "", childName = "";
    private bool grid, showDeleted;

    /// <summary>Connects file browsing and commands to the host, account selection and dialogs.</summary>
    public FilesViewModel(IStructuredHost host, ConnectionsViewModel accounts, IExternalActions external, Action connections, Action clearAccountScope, IDialogService? dialogs = null)
    {
        this.host = host;
        this.accounts = accounts;
        this.external = external;
        this.dialogs = dialogs;
        Connect = Command(connections);
        Back = Command(() => Step(-1), () => position > 0 || query.Length > 0);
        Forward = Command(() => Step(1), () => position + 1 < history.Count);
        Go = Command<Location>(location =>
        {
            if (location.Account.Length == 0 && scope.Length != 0) clearAccountScope(); // The header's choice changes, and that writes the line.
            else if (location != Current || Searching) Move(location, location.Account.Length == 0 ? ClientKey.Account.ToString() : nameof(Go));
        });
        SortColumn = Command<string>(key => SetOrder(key, key == SortKey && !Descending));
        ClearFilters = Command(() =>
        {
            SetOrder(nameof(FilesRow.Name), false);
            ShowDeleted = false;
            Search = "";
        });
        SubmitSearch = Command(Find);
        Retry = Command(async () =>
        {
            if (All) await accounts.LoadAccounts();
            else Reload();
        });
        ToggleView = Command(() => { Grid = !Grid; });
        // A row that was opened itself is the parameter, whatever else is selected; the menu passes none and means the one selected row.
        OpenOnline = Bind(opened => { Online(opened as FilesRow ?? Selected.Single()); return Task.CompletedTask; },
            opened => opened is FilesRow || Selected.Count == 1 && Current.Account.Length > 0 && Selected[0].Item.Deleted != true);
        Media = new(host);
        Versions = new(host, version => new(
            ClientText.Format(ClientKey.FilesVersion, DateTimeOffset.FromUnixTimeSeconds(version.Modified).LocalDateTime, ClientText.FormatSize((ulong)version.Size), version.Rev),
            Command(() => Download(version.Rev)), Command(() => Restore(version.Rev))));
        SetUpActions();
        NewFolder = Command(CreateChild, () => CanCreate && PathNames.IsSingleSegment(ChildName));
    }

    /// <summary>Whether listings include deleted items.</summary>
    public bool ShowDeleted { get => showDeleted; set {
        if (!SetProperty(ref showDeleted, value)) return;
        Pressed(nameof(ClientKey.FilesShowDeleted), value.ToString());
        Reset();
    } }

    /// <summary>Name entered for the new child folder.</summary>
    public string ChildName { get => childName; set { if (SetProperty(ref childName, value)) NewFolder.RaiseCanExecuteChanged(); } }

    /// <summary>Whether the current location permits folder creation.</summary>
    public bool CanCreate => !All && !Searching;

    /// <summary>Creates a child folder at the current location.</summary>
    public AsyncRelayCommand NewFolder { get; }

    private async Task CreateChild()
    {
        var location = Current;
        var name = ChildName;
        var reply = await host.Call(HostMethods.For<CreateFolder>(), new CreateFolder(location.Account, location.Path, name));
        if (!reply.IsOk())
        {
            ErrorMessage = HostOutcomeText.Display(reply);
            return;
        }
        if (Current != location) return;
        if (ChildName == name) ChildName = "";
        ShowChanges();
    }

    public Location Current => history[position];
    public Location AccountsRoot { get; } = new("", "");
    public bool CanBrowse => !All;
    public bool All => Current.Account.Length == 0;
    public bool Grid { get => grid; private set => SetProperty(ref grid, value); }
    public IReadOnlyList<FilesRow> Rows => rows.Items;
    public string? SearchLabel => All ? null : ClientText.Get(ClientKey.FilesSearch);
    public string Search { get => search; set { if (SetProperty(ref search, value) && value.Length == 0 && query.Length != 0) Find(); } }
    public bool Searching => query.Length != 0;
    public string? SearchCaption => Searching ? ClientText.Format(ClientKey.FilesResults, query) : null;

    private string Label(Location place) => place.Path.Length > 0 ? place.Path.Split('/')[^1]
        : place.Account.Length > 0 ? AccountName.Label(accounts.Names, place.Account) : ClientText.Get(ClientKey.AllAccounts);

    public IEnumerable<Crumb> Crumbs
    {
        get
        {
            if (All)
            {
                yield return new(Label(Current), Current, true);
                yield break;
            }
            var place = new Location(Current.Account, "");
            yield return new(Label(place), place, Current == place);
            foreach (var part in Current.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                place = place with { Path = PathNames.Child(place.Path, part) };
                yield return new(part, place, place == Current);
            }
        }
    }

    public string BackTip => position > 0 ? ClientText.Format(ClientKey.FilesBackTo, Label(history[position - 1])) : ClientText.Get(ClientKey.FilesBack);
    public string ForwardTip => position + 1 < history.Count ? ClientText.Format(ClientKey.FilesForwardTo, Label(history[position + 1])) : ClientText.Get(ClientKey.FilesForward);
    public AsyncRelayCommand Connect { get; }
    public AsyncRelayCommand Back { get; }
    public AsyncRelayCommand Forward { get; }
    public AsyncRelayCommand Go { get; }
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand SubmitSearch { get; }
    public AsyncRelayCommand Retry { get; }
    public AsyncRelayCommand ToggleView { get; }
    public AsyncRelayCommand OpenOnline { get; }

    internal void Scope(string id)
    {
        scope = id;
        folderIds.Clear();
        history.Clear();
        history.Add(new(id, ""));
        position = 0;
        Navigate();
    }

    // The log keeps what was pressed, never the place, which would name the user's folders.
    private static void Pressed(string action, string detail = "") => LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, action, detail);

    // The user's way to a place; what the page does by itself calls Visit.
    private void Move(Location place, string action)
    {
        if (place != Current) Pressed(action);
        Visit(place);
    }

    internal void Visit(Location place)
    {
        if (Current != place)
        {
            history.RemoveRange(position + 1, history.Count - position - 1);
            history.Add(place);
            position++;
        }
        Navigate();
    }

    private void Step(int delta)
    {
        if (delta < 0 && Searching)
        {
            Search = "";
            return;
        }
        Pressed(delta < 0 ? nameof(ClientKey.FilesBack) : nameof(ClientKey.FilesForward));
        position += delta;
        Navigate();
    }

    internal void Up()
    {
        if (Current.Path.Length > 0) Move(Current with { Path = PathNames.Parent(Current.Path) }, nameof(ClientKey.FilesAncestors));
        else if (scope.Length == 0 && !All) Move(new("", ""), nameof(ClientKey.FilesAncestors));
    }

    internal void Open(FilesRow row)
    {
        if (row.Item.Deleted == true) return;
        if (row.Account != null) Move(new(row.Account, ""), ClientKey.Account.ToString());
        else if (row.Item.IsFolder)
        {
            var place = new Location(Current.Account, row.Path);
            folderIds[place] = row.Item.Id;
            Move(place, nameof(FilesRow));
        }
        else OpenOnline.Execute(row);
    }

    private void Online(FilesRow row)
    {
        external.OpenLink(row.Item.IsFolder ? DropboxFolderLink.Build(row.Path) : DropboxFolderLink.File(row.Parent, row.Name));
        // The failure of an earlier launch is settled; a folder that could not be read still is not.
        if (!ReadFailed) ClearError();
    }

    private void Find()
    {
        var text = Search.Trim();
        if (text == query || All) return;
        query = text;
        Reset();
    }

    private void Navigate()
    {
        ChildName = "";
        query = "";
        Search = "";
        Reset();
    }

    private void Reset()
    {
        cursor = null;
        complete = false;
        rows.Clear();
        Publish();
        Selection([]);
        ChangedLocation();
        Reload();
    }

    private void ChangedLocation()
    {
        RefreshActions();
        foreach (var name in new[] { nameof(Current), nameof(All), nameof(CanBrowse), nameof(CanCreate), nameof(SearchLabel), nameof(NeedsConnection), nameof(Crumbs),
            nameof(Searching), nameof(FilterActive), nameof(SearchCaption), nameof(BackTip), nameof(ForwardTip) }) OnPropertyChanged(name);
        NewFolder.RaiseCanExecuteChanged();
        Back.RaiseCanExecuteChanged();
        Forward.RaiseCanExecuteChanged();
    }

    public AsyncRelayCommand SortColumn { get; }
    public string NameHeading => Heading(nameof(FilesRow.Name), ClientKey.Name);
    public string ModifiedHeading => Heading(nameof(FilesRow.Modified), ClientKey.FilesModified);
    public string SizeHeading => Heading(nameof(FilesRow.Size), ClientKey.FilesSize);

    private string Heading(string key, ClientKey label) => key != SortKey ? ClientText.Get(label)
        : ClientText.Format(Descending ? ClientKey.FilesSortDown : ClientKey.FilesSortUp, ClientText.Get(label));

    public string SortKey { get => rows.Sort; set { if (value != null) SetOrder(value, Descending); } }
    public bool Descending { get => rows.Descending; set => SetOrder(SortKey, value); }
    public bool FilterActive => ShowDeleted || Searching || SortKey != nameof(FilesRow.Name) || Descending;

    private void SetOrder(string key, bool descending)
    {
        if (key == SortKey && descending == Descending) return;
        rows.Order(key, descending);
        foreach (var name in new[] { nameof(SortKey), nameof(Descending), nameof(NameHeading), nameof(ModifiedHeading), nameof(SizeHeading), nameof(FilterActive) }) OnPropertyChanged(name);
        Publish();
    }

    private void Publish()
    {
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Empty));
    }

    public IReadOnlyList<FilesRow> Selected { get; private set; } = [];

    internal void Selection(IReadOnlyList<FilesRow> items)
    {
        if (!Selected.SequenceEqual(items)) ClearMedia();
        Selected = items;
        RefreshActions();
        OpenOnline.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(DetailFields));
    }

    public FilesViewModel? Detail => Selected.Count == 0 ? null : this;
    public string Title => Selected.Count == 1 ? Selected[0].Name : ClientText.Format(ClientKey.FilesSelected, Selected.Count);

    public IEnumerable<Field> DetailFields
    {
        get
        {
            if (Selected.Count == 0) yield break;
            if (Selected.Count == 1)
            {
                var row = Selected[0];
                yield return new(ClientText.Get(ClientKey.ActivityKind), row.Kind);
                if (!All)
                {
                    var account = Label(new(Current.Account, ""));
                    yield return new(ClientText.Get(ClientKey.Account), account);
                    yield return new(ClientText.Get(ClientKey.FilesLocation), row.Parent.Length == 0 ? account : row.Parent, Command(() => Move(Current with { Path = row.Parent }, nameof(ClientKey.FilesLocation))));
                    if (row.Modified.Length > 0) yield return new(ClientText.Get(ClientKey.FilesModified), row.Modified);
                }
            }
            if (Selected.Any(r => r.Item.Size.HasValue))
                yield return new(ClientText.Get(ClientKey.FilesSize), ClientText.FormatSize(Selected.Aggregate(0UL, (sum, r) => sum + (ulong)(r.Item.Size ?? 0))));
        }
    }
}
