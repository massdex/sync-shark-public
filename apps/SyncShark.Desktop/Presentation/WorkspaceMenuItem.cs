using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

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
}
