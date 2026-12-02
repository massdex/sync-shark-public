using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

/// <summary>One pair row in the tray menu and flyout, with its last Repair line and pending counts.</summary>
public sealed class TrayPairItem
{

    /// <summary>Wraps one pair status value.</summary>
    public TrayPairItem(PairStatus status)
    {
        Status = status;
    }

    /// <summary>The host's pair status.</summary>
    public PairStatus Status { get; }

    /// <summary>The pair identity.</summary>
    public string PairId => Status.PairId;

    /// <summary>The pair name.</summary>
    public string Name => Status.Name;

    /// <summary>The state word.</summary>
    public string StateText => Status.State switch
    {
        SyncState.Working => DesktopText.Get("Working"),
        SyncState.Watching => DesktopText.Get("Watching"),
        SyncState.Paused => DesktopText.Get("PausedState"),
        SyncState.Off => DesktopText.Get("Off"),
        SyncState.NeedsAttention => DesktopText.Get("NeedsAttention"),
        _ => string.Empty,
    };

    /// <summary>The last Repair line, or the honest not-yet answer.</summary>
    public string LastRepairLine => Status.LastRepairFinished is {} finished
        ? DesktopText.Format("LastRepairFinishedFormat", Massdex.SyncShark.Desktop.ViewModels.Runs.RunRowViewModel.LocalTime(finished))
        : DesktopText.Get("NoRepairYet");

    /// <summary>The open-notice count.</summary>
    public int OpenNoticeCount => Status.OpenNoticeCount;

    /// <summary>Whether this pair has open notices.</summary>
    public bool HasNotices => OpenNoticeCount > 0;

    /// <summary>The open-notice count in words.</summary>
    public string NoticeText => OpenNoticeCount == 0
        ? DesktopText.Get("NoOpenNotices")
        : DesktopText.Format("OpenNoticesFormat", OpenNoticeCount);

    /// <summary>The changes waiting in Dropbox terms.</summary>
    public string WaitingText
    {
        get
        {
            if (!Status.ChangesWaitingToThisPc.HasValue || !Status.ChangesWaitingToDropbox.HasValue) return string.Empty;
            var parts = new List<string>();
            if (Status.ChangesWaitingToThisPc > 0)
            {
                parts.Add(DesktopText.Format("WaitingToPcFormat", Status.ChangesWaitingToThisPc));
            }

            if (Status.ChangesWaitingToDropbox > 0)
            {
                parts.Add(DesktopText.Format("WaitingToDropboxFormat", Status.ChangesWaitingToDropbox));
            }

            return parts.Count == 0 ? DesktopText.Get("NoChangesWaiting") : string.Join(", ", parts);
        }
    }

    /// <summary>The menu row label: name, state and waiting counts.</summary>
    public string MenuLabel => StateText.Length == 0 ? Name : Name + " - " + StateText + " (" + WaitingText + ")";
    /// <summary>Whether the pair is on.</summary>
    public bool IsOn => Status.IsOn;
}
