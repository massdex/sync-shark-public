using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop;

internal static class ExplorerMenu
{
    internal static async Task Dispatch(ExplorerRequest request, ShellViewModel shell)
    {
        var pairs = await shell.ReadCurrentPairsAsync();
        var path = PathNames.NormalizeLocalPath(request.Path);
        var folder = (File.GetAttributes(path) & FileAttributes.Directory) != 0;
        PairDef? best = null;
        string? relative = null;
        const int noMatchingRoot = -1;
        var depth = noMatchingRoot;
        foreach (var pair in pairs)
        {
            var root = PathNames.NormalizeLocalPath(pair.Definition.LocalRoot);
            var suffix = PathNames.Same(root,path) ? string.Empty : PathNames.RelativeUnderLocalRoot(root,path);
            if (suffix is null || root.Length <= depth) continue;
            (best,relative,depth) = (pair.Definition,suffix,root.Length);
        }
        if (best is null || !folder && relative == string.Empty) throw new InvalidDataException(DesktopText.Get("ExplorerOutsidePair"));
        await ExplorerHandlers.Commands[request.Operation].Run(shell,best,relative!,folder);
    }
}
