using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Tray;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Uses raw pages where the released CLI has no structured snapshot; never invents fixture rows.</summary>
internal sealed class LiveWorkspace : ViewModelBase, IWorkspace
{
    private readonly CancellationTokenSource lifetime = new();
    private NavigationItem selected;

    internal LiveWorkspace(IReleasedHost commands, IDialogService dialogs, IUiDispatcher dispatcher, ThemeService themes)
    {
        NavigationItem Page(string title, string icon, string first, Func<ReleasedCommand,bool> includes)
        {
            var rows = ReleasedCommand.Catalog.Where(includes).OrderByDescending(c => c.Spelling == first);
            var page = new LiveCommandPage(DesktopText.Get(title), rows, commands, dialogs, lifetime.Token);
            return new(page.Title, icon, page);
        }
        Navigation = [Page("HomePage", "home", "status", c => c.Key is "Status" or "HostStart" or "HostStop" or "Pause" or "Resume"),
            Page("ActivityTab", "activity", "logs", c => c.Key is "Logs" or "Repair"),
            Page("NavFolderPairs", "folder", "pairs list", c => c.Spelling.StartsWith("pairs", StringComparison.Ordinal) || c.Key is "IgnoresList" or "IgnoresSet" or "MakeOnlineOnly" or "KeepOnThisPc" or "OnlineOnlyList"),
            Page("NeedsAttentionTab", "attention", "notices", c => c.Spelling.StartsWith("notices", StringComparison.Ordinal) || c.Key is "Retry" or "Ignore"),
            Page("ConnectionsPage", "cloud", "accounts connect", c => c.Key is "AccountsConnect" or "AccountsDisconnect"),
            new(DesktopText.Get("SettingsPage"), "settings", new Settings.SettingsViewModel(themes))];
        selected = Navigation[0];
        ((LiveCommandPage)Navigation[1].ViewModel).Output = DesktopText.Get("RunIdsNeeded");
        ((LiveCommandPage)Navigation[3].ViewModel).Output = DesktopText.Get("NoticeIdNeeded");
        void Open(int index) { SelectedNavigation = Navigation[index]; ShowWindowRequested?.Invoke(); }
        Tray = new(null, dispatcher, null, () => Open(0), () => Open(1), _ => Open(2), () => QuitRequested?.Invoke());
        ((LiveCommandPage)Navigation[0].ViewModel).Completed += (command, reply) =>
        {
            if (command.Key == "Status") Tray.ApplyRaw(HostOutcomeText.Terminal(reply));
        };
        ConnectionsPage = Command(() => Open(4));
        Tray.ConnectionsPage = ConnectionsPage;
        Tray.SettingsPage = Command(() => Open(5));
        HideWindow = Command<Action>(hide => hide());
    }

    public event Action? ShowWindowRequested;
    public event Action? QuitRequested;
    public TrayViewModel Tray { get; }
    public AsyncRelayCommand HideWindow { get; }
    public AsyncRelayCommand ConnectionsPage { get; }
    public IReadOnlyList<NavigationItem> Navigation { get; }
    public NavigationItem SelectedNavigation
    {
        get => selected;
        set
        {
            if (value == null || !SetProperty(ref selected, value)) return;
            OnPropertyChanged(nameof(CurrentViewModel));
            if (value.ViewModel is LiveCommandPage page && page.Selected.Spelling == "pairs list") page.Run.Execute(null);
        }
    }
    public object CurrentViewModel => selected.ViewModel;
    public bool IsInteractionEnabled => true;
    public bool IsConnecting => false;
    public bool ShowConnectionPanel => false;
    public bool HasBanner => false;
    public bool ActivityRetryVisible => false;

    public Task LoadAsync() => ((LiveCommandPage)Navigation[0].ViewModel).Run.ExecuteAsync();

    public void Dispose() { lifetime.Cancel(); Tray.Dispose(); lifetime.Dispose(); }
}
