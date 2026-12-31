using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>One <see cref="NoticeAction"/> on Windows: its glyph and the command that runs it. <see cref="All"/> is the one list the row menu
/// and the detail panel take theirs from; <see cref="Set"/> is the title row's.</summary>
/// <param name="Action">What it does, and its words.</param>
/// <param name="Icon">The glyph's name.</param>
/// <param name="Command">The command of the page that runs it.</param>
/// <param name="CountKey">The title row's label with the number of notices; without it the label has no number.</param>
/// <param name="ForUnlinked">Whether the detail panel offers it for an unlinked folder.</param>
public sealed record NoticeActionDisplay(NoticeAction Action, string Icon, Func<NoticesViewModel, AsyncRelayCommand> Command,
    ClientKey? CountKey = null, bool ForUnlinked = false) : IValueConverter
{
    /// <summary>The action's words.</summary>
    public string Label => ClientText.Format(Action.Label, Text.DesktopText.Device);

    internal static readonly NoticeActionDisplay
        Retry = new(NoticeAction.Retry, "sync", v => v.Retry, ClientKey.NoticeRetryAll), Ignore = new(NoticeAction.Ignore, "pause", v => v.Ignore, ClientKey.NoticeIgnoreAll),
        MuteFile = new(NoticeAction.MuteFile, "stop", v => v.Mute), MuteFolder = MuteFile with { Action = NoticeAction.MuteFolder },
        Restore = new(NoticeAction.Restore, "play", v => v.Restore, ClientKey.NoticeUnhideAll),
        SyncAgain = new(NoticeAction.SyncAgain, "sync", v => v.SyncAgain, ForUnlinked: true), KeepNotSynced = new(NoticeAction.KeepNotSynced, CommandGlyph.BrokenSync, v => v.KeepNotSynced, ForUnlinked: true),
        Exclude = new(NoticeAction.Exclude, "folder", v => v.Exclude), KeepDropboxOnly = new(NoticeAction.KeepDropboxOnly, "cloud", v => v.KeepDropboxOnly),
        Rename = new(NoticeAction.Rename, "edit", v => v.Rename), Swap = new(NoticeAction.Swap, CommandGlyph.Paste, v => v.Swap),
        ChooseDevice = new(NoticeAction.ChooseDevice, CommandGlyph.Device, v => v.ChooseDevice), ChooseDropbox = new(NoticeAction.ChooseDropbox, "cloud", v => v.ChooseDropbox),
        Delete = new(NoticeAction.Delete, "delete", v => v.Delete), UseThisVersion = new(NoticeAction.UseThisVersion, CommandGlyph.Device, v => v.UseThisVersion);

    /// <summary>Every action, in the order the row menu shows them.</summary>
    internal static readonly NoticeActionDisplay[] All = [UseThisVersion, ChooseDevice, ChooseDropbox, Retry, Ignore, MuteFile, Restore, SyncAgain, KeepNotSynced, Exclude, KeepDropboxOnly, Rename, Swap, Delete];
    /// <summary>The actions the title row offers for the whole filtered set, in its order.</summary>
    internal static readonly NoticeActionDisplay[] Set = [Retry, Ignore, Restore, Exclude, KeepDropboxOnly, Rename, Swap, KeepNotSynced];

    // Resource keys of the workspace theme.
    private const string AvailableNoticeAction = nameof(AvailableNoticeAction), AttentionBrush = nameof(AttentionBrush);

    /// <summary>New entries for every notice action, for the menu of a row; an action the row does not offer is not shown. Retry is disabled while its pair cannot run it.</summary>
    public static WorkspaceMenuItem[] RowMenu => All.Select(action => {
        var item = WorkspaceMenuItem.Entry(action.Label, action.Icon);
        item.SetResourceReference(FrameworkElement.StyleProperty, AvailableNoticeAction);
        if (action == ChooseDropbox) item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding(nameof(NoticeRow.Service)) { Converter = action, FallbackValue = action.Label });
        if (action == MuteFile) item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding(nameof(NoticeRow.Mute)) { Converter = action, FallbackValue = action.Label });
        if (action == Retry) item.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(NoticeRow.RetryVisibility)) { FallbackValue = Visibility.Collapsed });
        if (action == Delete) ((CommandGlyph)item.Icon).SetResourceReference(Control.ForegroundProperty, AttentionBrush);
        item.SetBinding(MenuItem.CommandProperty, new Binding(nameof(NoticeRow.Actions)) { Converter = action, FallbackValue = null });
        item.SetBinding(MenuItem.CommandParameterProperty, new Binding(nameof(NoticeRow.Target)) { FallbackValue = null });
        return item;
    }).ToArray();

    /// <summary>For a binding: this action's command on the row's view model, or the label the row gives an action.</summary>
    object? IValueConverter.Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is NoticesViewModel view ? Command(view) : value is ClientKey service ? ClientText.Get(Action.Label, service) : (value as NoticeActionDisplay)?.Label;

    object? IValueConverter.ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
