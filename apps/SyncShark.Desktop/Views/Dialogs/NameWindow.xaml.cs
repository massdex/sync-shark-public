using System.Windows;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.Views.Dialogs;

/// <summary>Asks for a new name in the app's own style.</summary>
public partial class NameWindow : Window
{
    /// <summary>Creates the dialog with the current name selected.</summary>
    public NameWindow(string current)
    {
        InitializeComponent();
        NameBox.Text = current;
        // The box also commits when it loses focus; here that is the way to the Cancel button, so only Enter accepts.
        NameBox.Commit = Command(() => { if (NameBox.IsKeyboardFocused) DialogResult = true; });
        NameBox.Cancel = Command(() => DialogResult = false);
    }

    /// <summary>Shows the dialog; null when the user cancels.</summary>
    internal static string? Ask(string current)
    {
        var window = new NameWindow(current) { Owner = Application.Current?.MainWindow };
        return window.ShowDialog() == true ? window.NameBox.Text : null;
    }

    private static AsyncRelayCommand Command(Action action) => new(_ => { action(); return Task.CompletedTask; }, null,
        error => global::SyncShark.Cli.Shared.LogFiles.Result(nameof(NameWindow), error.GetType().Name, detail: error.Message));
}
