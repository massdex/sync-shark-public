using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

public sealed partial class HomeViewModel
{
    private bool shownHome;
    private (string? Pair,PairActivityKind? Kind,TrayState Coarse,string? Error) announcement;
    internal object Announcement=>announcement;
    private void Announce(PairActivityKind? kind) {
        var next=(Selected?.Definition.Id,kind,Coarse,Selected?.ProblemText);
        if(next!=announcement) { announcement=next; OnPropertyChanged(nameof(Announcement)); }
    }
    private HomeActivityCard? card;
    public HomeActivityCard? Card { get=>card; private set {
        var old=card; if(!SetProperty(ref card,value)) return;
        if(old?.Headline!=value?.Headline) OnPropertyChanged(nameof(PairState));
        if(old?.Mark!=value?.Mark) OnPropertyChanged(nameof(State));
    } }
    internal void ShowActivity(bool shown) { shownHome=shown; UpdateActivity(); }
    private readonly System.Windows.Threading.DispatcherTimer countdown=new() {Interval=TimeSpan.FromTicks(TimeSpan.TicksPerSecond)};
    internal bool CountdownEnabled => countdown.IsEnabled;
    private void UpdateActivity() => UpdateActivity(DateTimeOffset.UtcNow);
    internal void UpdateActivity(DateTimeOffset now) {
        var pair=Selected;
        var activity=shownHome && !starting && HostConnectionStateMapper.IsUsable(HostConnectionStateMapper.Map(status))
            && pair is { Running:true, CurrentLog:not null } && PairStateMapper.ShowsActivity(pair) ? pair.Activity : null;
        Card=activity==null ? null : HomeActivityCard.From(activity,pair!,now,DesktopText.Get("ThisPc"),DesktopText.Device);
        countdown.IsEnabled=activity is { Kind:PairActivityKind.WaitForRetry or PairActivityKind.WaitForDropbox,RetryAtUtc:{} due } && due>now;
        Announce(activity?.Kind);
    }
}
