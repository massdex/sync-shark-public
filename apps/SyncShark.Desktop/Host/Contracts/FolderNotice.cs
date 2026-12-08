namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The host reports an unexpected copy by code, not by its localized message or a retry action.</summary>
internal static class FolderNotice
{
    internal static bool Appeared(this ItemInfo item) => item.Code is nameof(TextKey.InfoAppearedOnPc) or nameof(TextKey.InfoAppearedInDropbox);
}
