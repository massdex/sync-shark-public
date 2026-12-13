using System.ComponentModel;
using System.Windows;

namespace Massdex.SyncShark.Desktop.Views.Shell;

/// <summary>The one window shell. Closing hides it to the tray; only Quit ends the Desktop.</summary>
public partial class MainWindow : Window
{
    /// <summary>Creates the window.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        StateChanged += (_,_)=>UpdatePageVisibility(); IsVisibleChanged += (_,_)=>UpdatePageVisibility(); DataContextChanged += (_,_)=>UpdatePageVisibility();
    }

    private void UpdatePageVisibility() { if(DataContext is ViewModels.ShellViewModel shell) shell.WindowShown(IsVisible && WindowState!=WindowState.Minimized); }

    private void WorkspaceAvailable(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsVisible: true, IsEnabled: true, DataContext: ViewModels.ShellViewModel { IsInteractionEnabled: true } shell })
            _ = shell.Accounts.LoadAccounts();
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeWindow(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void ToggleSidebar(object sender, RoutedEventArgs e) {
        bool collapse = Sidebar.ActualWidth > 60;
        Sidebar.Width = new GridLength(collapse ? 58 : 196);
        Rail.Tag = collapse ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Application.Current is App app && !app.IsQuitting)
        {
            e.Cancel = true;
            if (DataContext is Massdex.SyncShark.Desktop.ViewModels.IWorkspace shell) shell.HideWindow.Execute((Action)Hide);
            else Hide();
        }
    }
}
