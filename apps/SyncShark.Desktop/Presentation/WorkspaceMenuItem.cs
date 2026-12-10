using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>A labelled glyph entry in the workspace action menu.</summary>
public sealed class WorkspaceMenuItem : MenuItem
{
    internal static ContextMenu Menu() => new() { Style = (Style)Application.Current.FindResource("WorkspaceMenu") };

    internal static WorkspaceMenuItem Entry(string label, string glyph, ICommand? command = null, object? parameter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(glyph, nameof(CommandGlyph.IconName));
        return new() { Header = label, Icon = new CommandGlyph { IconName = glyph }, Command = command, CommandParameter = parameter };
    }

    /// <summary>
    /// New entries for the shared pause durations, in <see cref="PauseChoice.All"/> order. Each carries its choice in Tag and
    /// CommandParameter and runs the pause command held in the Tag of the menu or submenu that lists it.
    /// </summary>
    public static WorkspaceMenuItem[] PauseChoices => PauseChoice.All.Select(choice => {
        var item = Entry(DesktopText.Get(choice.TextKey), PauseChoice.ResumeAt(choice.Choice) == null ? "pause" : "history", parameter: choice.Choice);
        item.Tag = choice.Choice;
        item.SetBinding(CommandProperty, new Binding { Path = new PropertyPath(TagProperty), RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ItemsControl), 1) });
        return item;
    }).ToArray();
}
