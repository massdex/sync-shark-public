using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>Presents pair-scoped visible or ignored notices and their single-row actions.</summary>
public sealed class NoticesViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private PairInfo? pair;
    private ItemInfo? row;
    private bool ignored;
    private string output = string.Empty;
    /// <summary>Binds notice actions to the host and confirmation service.</summary>
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs)
    {
        this.host = host; pair = host.Pairs.FirstOrDefault();
        Retry = Command(() => Apply("item.retry"), () => HasTarget && Allowed("retry"));
        Ignore = Command(() => Apply("item.setIgnored"), () => HasTarget && Allowed("ignore"));
        Restore = Command(() => Apply("item.setIgnored"), () => HasTarget && Allowed("restore"));
        Exclude = Command(async () =>
        {
            if (Ignored || Row?.Path is not { Length: > 0 } path || Pair is not {} target) return;
            var side = dialogs.ChooseExclusionSide(target.Definition.Id, path);
            if (side is "local" or "dropbox") Finish(target.Definition.Name,await host.Call("pair.setExclusion",new SetExclusion(target.Definition.Id,side=="dropbox"?SetExclusion.Remote:"local",path,true)));
        }, () => HasTarget && !Ignored);
        Delete = Command(async () => {
            if (Ignored || Row?.Version is not {} token || Row.Path is not {} path || Pair is not {} target) return;
            if (!dialogs.Confirm(ConfirmRequest.DeletePcFile(target.Definition.Id, path))) return;
            Finish(target.Definition.Name,await host.Call("item.deleteRefusedVersion",new DeleteRefusedVersion(target.Definition.Id,path,token)));
        }, () => HasTarget && !Ignored && Allowed("deleteRefusedVersion") && Row?.Version != null);
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<PairInfo> Pairs => host.Pairs;
    /// <summary>The pair whose notice list is being displayed.</summary>
    public PairInfo? Pair { get => pair; set { if (SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Whether the page displays ignored notices rather than visible ones.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>The selected pair's notices matching the visible or ignored filter.</summary>
    public IReadOnlyList<ItemInfo> Rows { get; private set; } = [];
    /// <summary>The notice targeted by the next single-row action.</summary>
    public ItemInfo? Row { get => row; set { SetProperty(ref row,value); foreach (var action in new[] {Retry,Ignore,Restore,Exclude,Delete}) action.RaiseCanExecuteChanged(); } }
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output,value); }
    /// <summary>Requests another attempt for the selected notice path.</summary>
    public AsyncRelayCommand Retry { get; }
    /// <summary>Hides the selected notice without changing its file.</summary>
    public AsyncRelayCommand Ignore { get; }
    /// <summary>Unhides an ignored notice; it does not restore a file.</summary>
    public AsyncRelayCommand Restore { get; }
    /// <summary>Excludes the selected path on the chosen side without deleting copies.</summary>
    public AsyncRelayCommand Exclude { get; }
    /// <summary>Requests permanent deletion only after confirmation of a version-bound notice target.</summary>
    public AsyncRelayCommand Delete { get; }
    private bool Allowed(string action)=>Row?.Actions?.Contains(action)==true;
    private long generation;
    private bool HasTarget => !string.IsNullOrEmpty(Row?.Path) && Pair != null;
    private async Task Apply(string method) {
        if(Pair is not {} target || Row?.Path is not {} path) return;
        Finish(target.Definition.Name,method=="item.retry" ? await host.Call(method,new ItemPath(target.Definition.Id,path)) : await host.Call(method,new SetIgnored(target.Definition.Id,path,!Ignored)));
    }
    private void Finish(string name,ApiResult reply) { if(reply.IsOk()) Refresh(); Output=HostOutcomeText.ForPair(name,reply); }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Pairs));
        if (pair == null || !Pairs.Contains(pair)) { pair = Pairs.FirstOrDefault(p=>p.Definition.Id==pair?.Definition.Id)??Pairs.FirstOrDefault(); OnPropertyChanged(nameof(Pair)); }
        Row = null;
        var read=++generation; Rows=[];
        if (Pair != null) _ = ReadNotices(Pair,Ignored,read);
        OnPropertyChanged(nameof(Rows));
    }
    private async Task ReadNotices(PairInfo target,bool hidden,long read) {
        try { var items=new List<ItemInfo>(); string? after=null;
            do { var r=await host.Call("item.list",new ItemList(target.Definition.Id,hidden?ItemList.Ignored:ItemList.Notices,after));
                if(!r.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(r) is not {} page) throw new InvalidDataException(r.Reason??r.Status);
                items.AddRange(page.Items); after=page.Next;
            } while(after!=null); if(read!=generation || !ReferenceEquals(target,Pair)||hidden!=Ignored) return;
            Rows=items; OnPropertyChanged(nameof(Rows));
        } catch(Exception e) { if(read==generation&&ReferenceEquals(target,Pair)&&hidden==Ignored) Output=e.Message; }
    }
}
