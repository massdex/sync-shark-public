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
    private readonly IReleasedHost host;
    private ReleasedPair? pair;
    private ReleasedNotice? row;
    private bool ignored;
    private string output = string.Empty;
    /// <summary>Binds notice actions to the host and confirmation service.</summary>
    public NoticesViewModel(IReleasedHost host, IDialogService dialogs)
    {
        this.host = host; pair = host.Pairs.FirstOrDefault();
        Retry = Command(() => Apply("retry"), () => HasTarget && !Ignored);
        Ignore = Command(() => Apply("ignore"), () => HasTarget && !Ignored);
        Restore = Command(() => Apply("notices restore"), () => HasTarget && Ignored);
        Exclude = Command(() =>
        {
            if (Ignored || Row?.Path is not { Length: > 0 } path || Pair is not {} target) return;
            var side = dialogs.ChooseExclusionSide(target.Id, path);
            if (side is "local" or "dropbox") Finish(host.ForPair("notices exclude", target.Id, ("--rel", path), ("--side", side)));
        }, () => HasTarget && !Ignored);
        Delete = Command(() => {
            if (Ignored || Row?.Version is not {} token || Row.Path is not {} path || Pair is not {} target) return;
            if (!dialogs.Confirm(new(DesktopText.Get("NoticeDelete"), DesktopText.Format("DeleteConfirmation", target.Id, path), DesktopText.Get("NoticeDelete"), DesktopText.Get("CancelSafe"), true))) return;
            Finish(host.ForPair("notices delete", target.Id, ("--rel", path), ("--version", token)));
        }, () => HasTarget && !Ignored && Row?.Version != null);
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<ReleasedPair> Pairs => host.Pairs;
    /// <summary>The pair whose notice list is being displayed.</summary>
    public ReleasedPair? Pair { get => pair; set { if (SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Whether the page displays ignored notices rather than visible ones.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>The selected pair's notices matching the visible or ignored filter.</summary>
    public IEnumerable<ReleasedNotice> Rows => Pair?.Notices.Where(n => n.Ignored == Ignored) ?? Enumerable.Empty<ReleasedNotice>();
    /// <summary>The notice targeted by the next single-row action.</summary>
    public ReleasedNotice? Row { get => row; set { SetProperty(ref row,value); foreach (var action in new[] {Retry,Ignore,Restore,Exclude,Delete}) action.RaiseCanExecuteChanged(); } }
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
    private bool HasTarget => !string.IsNullOrEmpty(Row?.Path) && Pair != null;
    private void Apply(string command, params (string,string)[] extra)
    {
        if (!HasTarget) return;
        Finish(host.ForPair(command, Pair!.Id, new[] { ("--rel", Row!.Path!) }.Concat(extra).ToArray()));
    }
    private void Finish(CommandReply reply) { if (reply.Succeeded) Refresh(); Output = HostOutcomeText.Display(reply); }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Pairs));
        if (pair == null || !Pairs.Contains(pair)) { pair = Pairs.FirstOrDefault(); OnPropertyChanged(nameof(Pair)); }
        Row = null;
        if (Pair != null) Output = HostOutcomeText.Display(host.ForPair(Ignored ? "notices ignored" : "notices", Pair.Id));
        OnPropertyChanged(nameof(Rows));
    }
}
