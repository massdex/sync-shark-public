using System.Windows;
using System.Windows.Controls;

namespace Massdex.SyncShark.Desktop.Views.Shared;

/// <summary>The one Cancel / Confirm row of every confirmation dialog, with an optional alternate action.</summary>
public partial class ConfirmFooter : UserControl
{
    public ConfirmFooter() => InitializeComponent();
    public static readonly DependencyProperty CancelTextProperty = DependencyProperty.Register(nameof(CancelText), typeof(string), typeof(ConfirmFooter));
    public string? CancelText { get => (string?)GetValue(CancelTextProperty); set => SetValue(CancelTextProperty, value); }
    public static readonly DependencyProperty ConfirmTextProperty = DependencyProperty.Register(nameof(ConfirmText), typeof(string), typeof(ConfirmFooter));
    public string? ConfirmText { get => (string?)GetValue(ConfirmTextProperty); set => SetValue(ConfirmTextProperty, value); }
    public static readonly DependencyProperty AlternateTextProperty = DependencyProperty.Register(nameof(AlternateText), typeof(string), typeof(ConfirmFooter));
    /// <summary>The alternate action's words; none hides it.</summary>
    public string? AlternateText { get => (string?)GetValue(AlternateTextProperty); set => SetValue(AlternateTextProperty, value); }
    public static readonly DependencyProperty CanConfirmProperty = DependencyProperty.Register(nameof(CanConfirm), typeof(bool), typeof(ConfirmFooter), new(true));
    /// <summary>Whether Confirm is enabled, for example only once a preview is ready.</summary>
    public bool CanConfirm { get => (bool)GetValue(CanConfirmProperty); set => SetValue(CanConfirmProperty, value); }
    /// <summary>Whether the dialog closed through the alternate action.</summary>
    public bool AlternateChosen { get; private set; }
    private void ChooseAlternate(object sender, RoutedEventArgs e) { AlternateChosen = true; Window.GetWindow(this)!.DialogResult = true; }
    private void Confirm(object sender, RoutedEventArgs e) => Window.GetWindow(this)!.DialogResult = true;
}
