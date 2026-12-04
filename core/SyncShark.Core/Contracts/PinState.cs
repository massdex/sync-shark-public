namespace SyncShark.Core.Contracts;

// cfapi.h CF_PIN_STATE; each request applies to the held item only.
internal enum PinState { Unspecified, Pinned, Unpinned, Excluded }
