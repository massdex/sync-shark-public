using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop;

internal static partial class ExplorerHandlers
{
    private static Task ShowHistory(ShellViewModel shell, PairDef pair, string relative, bool folder) =>
        shell.ShowItemHistory(pair.Id, relative, folder);

    private static Task OpenOnline(ShellViewModel shell, PairDef pair, string relative, bool folder)
    {
        var remote = PathNames.RootedDropboxPath(pair.RemoteRoot, relative);
        var url = folder ? DropboxFolderLink.Build(remote) : DropboxFolderLink.Build(PathNames.Parent(remote)) +
            "?preview=" + Uri.EscapeDataString(Path.GetFileName(remote));
        shell.Runs.External.OpenDropboxFolder(url);
        return Task.CompletedTask;
    }
}
