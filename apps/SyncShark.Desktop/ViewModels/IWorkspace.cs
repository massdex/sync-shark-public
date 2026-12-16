using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Tray;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Window and tray lifetime shared by the live and structured fixture workspaces.</summary>
internal interface IWorkspace : IDisposable
{
    event Action? ShowWindowRequested;
    event Action? QuitRequested;
    TrayViewModel Tray { get; }
    AsyncRelayCommand HideWindow { get; }
    Task LoadAsync();
}
