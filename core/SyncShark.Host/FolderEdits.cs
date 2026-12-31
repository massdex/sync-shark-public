using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;

namespace SyncShark.Host;

/// <summary>Creates one folder in an account, and creates or renames one below a folder the user picked on this device.</summary>
internal sealed class FolderEdits(Host host, AccountBrowser browser)
{
    internal ApiResult CreateLocal(CreateLocalFolder p) => host.LocalFiles is ISelectedFiles folders
        ? new(ApiResult.Ok,CreatedLocalFolder.From(folders.CreateChild(p.LocalParent,p.Name))) : new(ApiResult.Unsupported);
    internal ApiResult RenameLocal(RenameLocalFolder p) {
        if(host.LocalFiles is not ISelectedFiles folders) return new(ApiResult.Unsupported);
        folders.RenameChild(p.LocalParent,p.OldName,p.Name,p.Expected.Facts());
        return new(ApiResult.Ok);
    }
    internal async Task<ApiResult> Create(CreateFolder p,CancellationToken ct) {
        var path=AccountBrowser.FilePath(AccountBrowser.AccountPath(p.DropboxPath()));
        var result=await AccountActions.CreateFolderAsync((await browser.Provider(p.Account,ct)).Writer,path,ct);
        return result.Outcome switch {
            Outcome.Transient when result == WriteResult.Cancelled => new(ApiResult.Cancelled),
            Outcome.Done => new(ApiResult.Ok,path),
            Outcome.Changed => new(ApiResult.Conflict,Reason:Text.Get(TextKey.ClashNameTaken,(TextArg.Path,path))),
            Outcome.Permanent when result.Error==nameof(TextKey.FailDropboxNameRejected) => new(ApiResult.Failed,Reason:Text.Get(TextKey.FailDropboxNameRejected,(TextArg.Path,path))),
            Outcome.Lost => new(ApiResult.Unknown,Reason:result.Error,Refusal:TextKey.RequestFailed),
            _ => new(ApiResult.Failed,Reason:result.Error,Refusal:TextKey.RequestFailed)
        };
    }
}
