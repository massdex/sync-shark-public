using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The action label and glyph for a notice button or menu item.
/// A label that carries a count keeps its own words and takes only the glyph.</summary>
public sealed record NoticeActionDisplay(string LabelKey, string Icon)
{
    public string Label => DesktopText.Get(LabelKey);

    internal static readonly NoticeActionDisplay MuteFile = new(nameof(ClientKey.NoticeMuteFile), "stop"), MuteFolder = new(nameof(ClientKey.NoticeMuteFolder), "stop");
    public static readonly NoticeActionDisplay Retry = new(nameof(ClientKey.NoticeRetry), "sync"), Ignore = new(nameof(ClientKey.NoticeIgnore), "pause"), Restore = new(nameof(ClientKey.NoticeUnhide), "play"),
        SyncAgain = new(nameof(ClientKey.NoticeSyncAgain), "sync"), KeepNotSynced = new(nameof(ClientKey.KeepNotSynced), CommandGlyph.BrokenSync), Exclude = new(nameof(ClientKey.NoticeExclude), "folder"),
        KeepDropboxOnly = new(nameof(ClientKey.NoticeKeepDropboxOnly), "cloud"), Rename = new(nameof(ClientKey.RenameTitle), "edit"), Swap = new(nameof(ClientKey.SwapCharacter), CommandGlyph.Paste),
        Delete = new(nameof(ClientKey.NoticeDelete), "delete");
}
