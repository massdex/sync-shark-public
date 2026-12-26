using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Tray;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Builds the right-click menu of the tray icon from the tray's current state.</summary>
internal static class TrayMenu
{
    internal static ContextMenu Build(TrayViewModel model)
    {
        var menu = WorkspaceMenuItem.Menu();
        WorkspaceMenuItem Info(string label, string glyph)
        {
            var item = WorkspaceMenuItem.Entry(label, glyph);
            item.IsEnabled = false;
            return item;
        }

        menu.Items.Add(Info(model.MenuStateLine, "info"));
        menu.Items.Add(new Separator());
        foreach (var pair in model.Pairs)
        {
            var root = WorkspaceMenuItem.Entry(pair.MenuLabel, "folder");
            root.Items.Add(Info(pair.LastRepairLine, "history"));
            root.Items.Add(Info(pair.NoticeText, "attention"));
            var cancel = pair.Status.CanCancelRepair;
            var repair = WorkspaceMenuItem.Entry(ClientText.Get(cancel ? ClientKey.Cancel : ClientKey.RunKindRepair), cancel ? "close" : "sync", model.SyncNowPair, pair);
            if (!cancel) repair.ToolTip = model.DisabledReason;
            root.Items.Add(repair);
            menu.Items.Add(root);
        }
        menu.Items.Add(new Separator());
        var pause = WorkspaceMenuItem.Entry(model.PauseResumeText, model.PauseResumeGlyph, model.PauseResumeCommand);
        pause.IsEnabled = model.CanAct;
        pause.ToolTip = model.DisabledReason;
        menu.Items.Add(pause);
        var sync = WorkspaceMenuItem.Entry(model.SyncAllText, "sync", model.SyncAllCommand);
        sync.ToolTip = model.DisabledReason;
        menu.Items.Add(sync);
        menu.Items.Add(WorkspaceMenuItem.Entry(ClientText.Get(ClientKey.OpenSyncShark), "home", model.OpenSyncSharkCommand));
        menu.Items.Add(WorkspaceMenuItem.Entry(ClientText.Get(ClientKey.Quit), "close", model.QuitCommand));
        return menu;
    }
}
