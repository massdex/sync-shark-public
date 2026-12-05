namespace SyncShark.Core.Contracts;

// cfapi.h CF_PIN_STATE; a recursive request (Keep, Free up space) applies to the whole subtree.
internal enum PinState { Unspecified, Pinned, Unpinned, Excluded }
