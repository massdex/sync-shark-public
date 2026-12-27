using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host.Presentation;

/// <summary>One action a notice can offer, the same in every client. Which clients' menus show it, and in which order, is theirs to say.</summary>
/// <param name="Word">The action's word, as the host lists it for a notice.</param>
/// <param name="Label">The key of its words.</param>
/// <param name="State">The folder state a Save gives the item; null for an action that is no Save.</param>
/// <param name="Effect">The key of what that Save does with an item, for its preview.</param>
public sealed record NoticeAction(string Word, ClientKey Label, string? State = null, ClientKey? Effect = null)
{
    /// <summary>An action without a Save.</summary>
    public static readonly NoticeAction Retry = new(NoticeOffer.Retry, ClientKey.Retry), Ignore = new(NoticeOffer.Ignore, ClientKey.NoticeIgnore),
        Restore = new(NoticeOffer.Restore, ClientKey.NoticeUnhide), Rename = new(NoticeOffer.Rename, ClientKey.RenameTitle), Swap = new(NoticeOffer.Swap, ClientKey.SwapCharacter),
        ChooseDevice = new(NoticeOffer.ChooseDevice, ClientKey.UseThisVersion), ChooseDropbox = new(NoticeOffer.ChooseDropbox, ClientKey.UseDropboxVersion),
        Delete = new(NoticeOffer.DeleteRefusedVersion, ClientKey.NoticeDelete), UseThisVersion = new(NoticeOffer.UseThisVersion, ClientKey.UseThisVersion);
    /// <summary>Always ignore, in the words for a file or for a folder.</summary>
    public static readonly NoticeAction MuteFile = new(NoticeOffer.Mute, ClientKey.NoticeMuteFile), MuteFolder = new(NoticeOffer.Mute, ClientKey.NoticeMuteFolder);
    /// <summary>A Save of the item's folder state.</summary>
    public static readonly NoticeAction Exclude = new(NoticeOffer.Exclude, ClientKey.NoticeExclude, FolderStateChange.NotSynced, ClientKey.FolderKeepBoth),
        KeepNotSynced = new(NoticeOffer.KeepNotSynced, ClientKey.KeepNotSynced, FolderStateChange.NotSynced, ClientKey.FolderKeepBoth),
        KeepDropboxOnly = new(NoticeOffer.KeepDropboxOnly, ClientKey.NoticeKeepDropboxOnly, FolderStateChange.DropboxOnly, ClientKey.NoticeKeptDropboxOnly),
        SyncAgain = new(NoticeOffer.SyncAgain, ClientKey.NoticeSyncAgain, FolderStateChange.Synced, ClientKey.FolderSynced);
}
