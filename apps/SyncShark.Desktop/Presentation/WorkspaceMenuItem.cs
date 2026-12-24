using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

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
        var item = Entry(ClientText.Get(choice.TextKey), PauseChoice.ResumeAt(choice.Choice) == null ? "pause" : "history", parameter: choice.Choice);
        item.Tag = choice.Choice;
        item.SetBinding(CommandProperty, new Binding { Path = new PropertyPath(TagProperty), RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ItemsControl), 1) });
        return item;
    }).ToArray();

    // Resource keys of the workspace theme.
    private const string AvailableNoticeAction = nameof(AvailableNoticeAction), AttentionBrush = nameof(AttentionBrush);

    /// <summary>New entries for every notice action, for the menu of a row; an action the row does not offer is not shown.</summary>
    public static WorkspaceMenuItem[] NoticeActions => NoticeActionDisplay.All.Select(action => {
        var item = Entry(action.Label, action.Icon);
        item.SetResourceReference(StyleProperty, AvailableNoticeAction);
        if (action == NoticeActionDisplay.MuteFile) item.SetBinding(HeaderProperty, new Binding(nameof(NoticeRow.Mute)) { Converter = action, FallbackValue = action.Label });
        if (action == NoticeActionDisplay.Delete) ((CommandGlyph)item.Icon).SetResourceReference(ForegroundProperty, AttentionBrush);
        item.SetBinding(CommandProperty, new Binding(nameof(NoticeRow.Actions)) { Converter = action, FallbackValue = null });
        item.SetBinding(CommandParameterProperty, new Binding(nameof(NoticeRow.Target)) { FallbackValue = null });
        return item;
    }).ToArray();
}
