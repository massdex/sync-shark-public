using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The owning pair and item returned by a current-notices query.</summary>
public sealed record NoticeTarget(string PairId, string PairName, ItemInfo Item, bool Hidden);

public sealed record NoticeRow(NoticeTarget Target,AsyncRelayCommand? OpenPairCommand)
    {
        public string PairName => Target.PairName;
        public string Title => Target.Item.Path ?? Text.DesktopText.Get("Notices");
        public string? Subtitle => Target.Item.Text;
        public string? FileName => Target.Item.Path;
        public string IconName => "attention";
    }

/// <summary>Current notices and the commands shared by the page, Home and tray.</summary>
public sealed class NoticesViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private PairInfo? pair;
    private NoticeTarget? selected;
    private IReadOnlyList<ItemInfo> items = [];
    private bool ignored;
    private string search = string.Empty, output = string.Empty;
    private long generation;

    /// <summary>Bind commands to an explicit row or the page's selected notice.</summary>
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs)
    {
        this.host = host;
        pair = host.Pairs.FirstOrDefault();
        Retry = Action(t => Allows(t,"retry"), t => host.Call("item.retry", new ItemPath(t.PairId,t.Item.Path!)));
        Ignore = Action(t => !t.Hidden && Allows(t,"ignore"), t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,true)));
        Restore = Action(t => t.Hidden && Allows(t,"restore"), t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,false)));
        Exclude = Action(t => !t.Hidden, t => dialogs.ChooseExclusionSide(t.PairId,t.Item.Path!) switch
        {
            "local" => host.Call("pair.setExclusion",new SetExclusion(t.PairId,"local",t.Item.Path!,true)),
            "dropbox" => host.Call("pair.setExclusion",new SetExclusion(t.PairId,SetExclusion.Remote,t.Item.Path!,true)),
            _ => null
        });
        Delete = Action(t => !t.Hidden && Allows(t,"deleteRefusedVersion") && !string.IsNullOrEmpty(t.Item.Version), t =>
            dialogs.Confirm(ConfirmRequest.DeletePcFile(t.PairName,t.Item.Path!))
                ? host.Call("item.deleteRefusedVersion",new DeleteRefusedVersion(t.PairId,t.Item.Path!,t.Item.Version!)) : null);
    }

    private static bool Allows(NoticeTarget target,string action) => target.Item.Actions?.Contains(action) == true;
    private NoticeTarget? Target(object? parameter) => parameter is null ? selected : parameter as NoticeTarget;
    private AsyncRelayCommand Action(Func<NoticeTarget,bool> allowed, Func<NoticeTarget,Task<ApiResult>?> send) => Bind(async parameter =>
    {
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) Refresh();
        Output = HostOutcomeText.ForPair(target.PairName,reply);
    }, parameter => Target(parameter) is {} target && !string.IsNullOrEmpty(target.Item.Path) && allowed(target));

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyCollection<PairInfo> Pairs => host.Pairs;
    /// <summary>Pair whose current notices are displayed.</summary>
    public PairInfo? Pair { get => pair; set { if (SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Show ignored notices instead of visible notices.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>Filter host text and paths without making another host call.</summary>
    public string Search { get => search; set { if (SetProperty(ref search,value)) Filter(); } }
    /// <summary>Current page rows after filtering.</summary>
    public IReadOnlyList<ItemInfo> Rows { get; private set; } = [];
    public string? ReadError { get; private set; }
    public string ItemCountLabel => Text.DesktopText.Format("NoticeItemCount",Rows.Count);
    public IEnumerable<NoticeRow> ActivityRows => pair is {} p ? Rows.Select(item=>new NoticeRow(new(p.Definition.Id,p.Definition.Name,item,Ignored),null)) : [];
    /// <summary>Capture the list's pair and visibility with its selection.</summary>
    public ItemInfo? Row
    {
        get => selected?.Item;
        set
        {
            selected = value != null && pair != null ? new(pair.Definition.Id,pair.Definition.Name,value,Ignored) : null;
            OnPropertyChanged();
            foreach (var command in new[] { Retry, Ignore, Restore, Exclude, Delete }) command.RaiseCanExecuteChanged();
        }
    }
    /// <summary>Last host outcome, including an unknown result.</summary>
    public string Output { get => output; private set => SetProperty(ref output,value); }
    /// <summary>Retry the item.</summary>
    public AsyncRelayCommand Retry { get; }
    /// <summary>Hide the notice.</summary>
    public AsyncRelayCommand Ignore { get; }
    /// <summary>Unhide the notice, not the file.</summary>
    public AsyncRelayCommand Restore { get; }
    /// <summary>Choose the side to exclude.</summary>
    public AsyncRelayCommand Exclude { get; }
    /// <summary>Confirm deletion of the refused version only.</summary>
    public AsyncRelayCommand Delete { get; }

    private void Filter()
    {
        Rows = search.Length == 0 ? items : items.Where(i =>
            i.Path?.Contains(search,StringComparison.OrdinalIgnoreCase) == true ||
            i.Text?.Contains(search,StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (Row != null && !Rows.Contains(Row)) Row = null;
        OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(ActivityRows));
    }

    /// <summary>Read current notices for this pair, discarding superseded responses.</summary>
    public void Refresh()
    {
        var read = ++generation;
        var pairs = Pairs;
        pair = pairs.FirstOrDefault(p => p.Definition.Id == pair?.Definition.Id) ?? pairs.FirstOrDefault();
        Row = null;
        items = []; Filter();
        OnPropertyChanged(nameof(Pairs)); OnPropertyChanged(nameof(Pair));
        if (pair != null) _ = ReadNotices(pair.Definition.Id,Ignored,read);
    }
    private async Task ReadNotices(string id,bool hidden,long read)
    {
        try
        {
            var result = new List<ItemInfo>(); string? after = null;
            do
            {
                var reply = await host.Call("item.list",new ItemList(id,hidden ? ItemList.Ignored : ItemList.Notices,after));
                if (read != generation) return;
                if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} page)
                    throw new InvalidDataException(reply.Reason ?? reply.Status);
                result.AddRange(page.Items); after = page.Next;
            } while (after != null);
            items = result; Filter();
            ReadError=null; OnPropertyChanged(nameof(ReadError));
        }
        catch (Exception e) { if (read == generation) { ReadError=e.Message; OnPropertyChanged(nameof(ReadError)); } }
    }
}
