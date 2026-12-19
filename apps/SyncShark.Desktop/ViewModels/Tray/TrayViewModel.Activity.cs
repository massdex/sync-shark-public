using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

public sealed partial class TrayViewModel
{
    internal (int First,int Count) Viewport;
    internal void RefreshActivity(StatusRead status,bool starting,IReadOnlyCollection<PairInfo> scoped) {
        int i=0;
        foreach(var row in scoped) {
            var state=TrayStateMapper.Map(status,starting,[row]);
            if(Pairs[i].State!=state || Pairs[i].Status.Activity!=row.Activity) Pairs[i]=new(row,state);
            i++;
        }
        ApplyState(TrayStateMapper.Map(status,starting),status.Pairs);
        feed.FollowFiles();
    }

    private void ApplyState(TrayState state, IReadOnlyList<PairInfo>? pairs = null)
    {
        State = state;
        var text = PairStateMapper.StateText(state);
        StateText = text;
        Tooltip = DesktopText.Format("SyncSharkTrayFormat", TooltipText(state, text, pairs));
    }

    private static string TooltipText(TrayState state, string fallback, IReadOnlyList<PairInfo>? pairs)
    {
        if (state is not (TrayState.Working or TrayState.Waiting)) return fallback;
        var pair = pairs?.FirstOrDefault(p => p.Running && p.Activity is {} a && PairStateMapper.ActivityState(a.Kind) == state);
        return pair?.Activity is {} activity ? HomeActivityCard.From(activity, pair, DateTimeOffset.Now, DesktopText.Get("ThisPc"), DesktopText.Device).Headline
            : state == TrayState.Working ? DesktopText.Get("HomeLiveUnavailable") : fallback;
    }
}
