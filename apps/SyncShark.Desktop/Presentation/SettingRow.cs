using System.Windows;
using System.Windows.Controls;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>One settings row, laid out by its Workspace style: title, optional hint and inline error on the left, the control (its content) on the right, then a divider.</summary>
public sealed class SettingRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SettingRow));
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(SettingRow));
    /// <summary>The explanation under the title, or null for none.</summary>
    public string? Hint { get => (string?)GetValue(HintProperty); set => SetValue(HintProperty, value); }
    public static readonly DependencyProperty ErrorProperty = DependencyProperty.Register(nameof(Error), typeof(string), typeof(SettingRow));
    /// <summary>Why the last change to this setting failed, or null.</summary>
    public string? Error { get => (string?)GetValue(ErrorProperty); set => SetValue(ErrorProperty, value); }
}
