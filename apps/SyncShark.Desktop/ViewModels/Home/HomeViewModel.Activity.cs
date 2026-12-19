using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

public sealed partial class HomeViewModel
{
    private bool shownHome;
    private Dictionary<string,string> headlines = [];
    internal event Action<string>? Announce;
    /// <summary>The observed operations in picker order. In All pairs, each operation carries its pair label.</summary>
    public IReadOnlyList<KeyValuePair<string,HomeActivityCard>> Operations { get; private set; } = [];
    private HomeActivityCard? card;
    public HomeActivityCard? Card { get=>card; private set {
        var old=card; if(!SetProperty(ref card,value)) return;
        if(old?.Headline!=value?.Headline) OnPropertyChanged(nameof(PairState));
        if(old?.Mark!=value?.Mark) OnPropertyChanged(nameof(State));
    } }
    internal void RefreshActivity() {
        var before=Selected;
        displayed=host.Pairs.Where(p=>selectedId==string.Empty || p.Definition.Id==selectedId).ToArray();
        if (before?.Activity?.RepairFolder != Selected?.Activity?.RepairFolder || before?.CanCancelRepair != Selected?.CanCancelRepair) {
            OnPropertyChanged(nameof(Selected)); Sync.RaiseCanExecuteChanged();
        }
        FollowFiles();
        UpdateActivity(); OnPropertyChanged(nameof(PairState)); OnPropertyChanged(nameof(State));
    }
    internal void ShowActivity(bool visible) {
        if(shownHome==visible) return;
        shownHome=visible; UpdateActivity();
        if(!visible) PauseHistory();
        else if(resume==null || shown.Day!=DateTime.Today) Reload();
        else {
            Notices.Refresh();
            resume();
            FollowFiles();
        }
    }
    private readonly System.Windows.Threading.DispatcherTimer countdown=new() {Interval=TimeSpan.FromTicks(TimeSpan.TicksPerSecond)};
    internal bool CountdownEnabled => countdown.IsEnabled;
    internal void UpdateActivity() => UpdateActivity(DateTimeOffset.UtcNow);
    internal void UpdateActivity(DateTimeOffset now) {
        var visible=shownHome && !starting && HostConnectionStateMapper.IsUsable(HostConnectionStateMapper.Map(status));
        var cards=new List<KeyValuePair<string,HomeActivityCard>>();
        var next=new Dictionary<string,string>(); var changed=new List<string>(); bool ticking=false;
        if(visible) foreach(var pair in displayed) {
            string? headline=null;
            if(pair is { Running:true, CurrentLog:not null, Activity:{} activity } && PairStateMapper.ShowsActivity(pair)) {
                var operation=HomeActivityCard.From(activity,pair,now,DesktopText.Get("ThisPc"),DesktopText.Device);
                headline=operation.Headline;
                cards.Add(new(SinglePair ? string.Empty : pair.Definition.Name,operation));
                ticking |= activity is { Kind:PairActivityKind.WaitForRetry or PairActivityKind.WaitForDropbox,RetryAtUtc:{} due } && due>now;
            }
            headline ??= PairStateMapper.StateText(TrayStateMapper.Map(status,starting,[pair]),pair);
            var label=HostOutcomeText.ForPair(pair.Definition.Name,headline);
            next.Add(pair.Definition.Id,label);
            if(headlines.GetValueOrDefault(pair.Definition.Id)!=label) changed.Add(label);
        }
        Card=SinglePair && cards.Count!=0 ? cards[0].Value : null;
        if(!Operations.SequenceEqual(cards)) { Operations=cards; OnPropertyChanged(nameof(Operations)); }
        countdown.IsEnabled=ticking;
        if(visible && Announce is {} announce) {
            headlines=next;
            if(changed.Count!=0) announce(string.Join(Environment.NewLine,changed));
        }
    }
}
