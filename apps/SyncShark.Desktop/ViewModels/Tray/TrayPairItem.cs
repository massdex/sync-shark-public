using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

/// <summary>One pair row in the tray menu and flyout, with its last Repair line and pending counts.</summary>
public sealed class TrayPairItem
{

    /// <summary>Wraps one pair status value and its state from the one tray state mapper.</summary>
    public TrayPairItem(PairInfo status, TrayState state)
    {
        Status = status; State = state;
    }

    /// <summary>The pair's state, mapped as the tray and Home map it.</summary>
    public TrayState State { get; }

    /// <summary>The host's pair status.</summary>
    public PairInfo Status { get; }

    /// <summary>The pair identity.</summary>
    public string PairId => Status.Definition.Id;

    /// <summary>The pair name.</summary>
    public string Name => Status.Definition.Name;

    /// <summary>The state word.</summary>
    public string StateText => TrayStateMapper.StateText(State);

    /// <summary>The last Repair line, or the honest not-yet answer.</summary>
    public string LastRepairLine => Status.LastSuccessfulFullEnd is {} finished
        ? DesktopText.Format("LastRepairFinishedFormat", Massdex.SyncShark.Desktop.ViewModels.Runs.RunRowViewModel.LocalTime(finished))
        : DesktopText.Get(Status.HistoryReadable ? "NoRepairYet" : "NotAvailableYet");

    /// <summary>The open-notice count.</summary>
    public long? OpenNoticeCount => Status.Notices;

    /// <summary>Whether this pair has open notices.</summary>
    public bool HasNotices => OpenNoticeCount > 0;

    /// <summary>The open-notice count in words.</summary>
    public string NoticeText => OpenNoticeCount is not {} count ? DesktopText.Get("Unavailable") : count == 0
        ? DesktopText.Get("NoOpenNotices")
        : DesktopText.Format("OpenNoticesFormat", count);

    /// <summary>The changes waiting in Dropbox terms.</summary>
    public string WaitingText => DesktopText.Get("NotAvailableYet");

    /// <summary>The menu row label: name, state and waiting counts.</summary>
    public string MenuLabel => StateText.Length == 0 ? Name : Name + " - " + StateText + " (" + WaitingText + ")";
}
