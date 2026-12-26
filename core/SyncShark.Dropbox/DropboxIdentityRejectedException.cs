namespace SyncShark.Dropbox;

/// <summary>Dropbox refused the identity request or supplied an identity inconsistent with the
/// credential.</summary>
public sealed class DropboxIdentityRejectedException(TextKey cause)
    : InvalidOperationException(Text.Get(cause));
