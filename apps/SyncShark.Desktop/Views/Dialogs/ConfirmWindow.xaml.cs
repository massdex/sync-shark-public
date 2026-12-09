using System.Windows;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Views.Dialogs;

/// <summary>The shared confirmation: a safe cancel default and a red button for destructive changes.</summary>
public partial class ConfirmWindow : Window
{
    /// <summary>Creates the dialog for one request.</summary>
    public ConfirmWindow(ConfirmRequest request)
    {
        InitializeComponent();
        DataContext = request;
        var danger = (Style)FindResource("DangerIconButton");
        if (request.IsDestructive) ConfirmButton.Style = danger;
        if (request.IsAlternateDestructive) AlternateButton.Style = danger;
    }

    /// <summary>Show the request modally; distinguish its primary and alternate actions from Cancel.</summary>
    internal static bool? Ask(ConfirmRequest request)
    {
        var window = new ConfirmWindow(request) { Owner = Application.Current?.MainWindow };
        return window.ShowDialog() == true ? !window.AlternateChosen : null;
    }

    /// <summary>Whether the user selected the alternate action in the confirmation window.</summary>
    public bool AlternateChosen { get; private set; }
    private void ChooseAlternate_Click(object sender, RoutedEventArgs e) { AlternateChosen = true; DialogResult = true; }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
