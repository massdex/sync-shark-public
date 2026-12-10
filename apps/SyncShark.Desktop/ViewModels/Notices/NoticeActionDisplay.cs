using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>How one notice action is shown wherever it is offered, its buttons and its confirmations' titles: its words and its glyph.
/// A label that carries a count keeps its own words and takes only the glyph.</summary>
public sealed record NoticeActionDisplay(string LabelKey, string Icon)
{
    public string Label => DesktopText.Get(LabelKey);

    public static readonly NoticeActionDisplay Retry = new(nameof(ClientKey.NoticeRetry), "sync"), Ignore = new(nameof(ClientKey.NoticeIgnore), "pause"), Restore = new(nameof(ClientKey.NoticeUnhide), "play"),
        SyncAgain = new(nameof(ClientKey.NoticeSyncAgain), "sync"), KeepNotSynced = new(nameof(ClientKey.KeepNotSynced), CommandGlyph.BrokenSync), Exclude = new(nameof(ClientKey.NoticeExclude), "folder"),
        KeepDropboxOnly = new(nameof(ClientKey.NoticeKeepDropboxOnly), "cloud"), Rename = new(nameof(ClientKey.RenameTitle), "edit"), Swap = new(nameof(ClientKey.SwapCharacter), CommandGlyph.Paste),
        Delete = new(nameof(ClientKey.NoticeDelete), "delete");
}
