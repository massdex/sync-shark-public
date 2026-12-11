namespace SyncShark.Core.Contracts;

/// <summary>The host's app-wide settings, saved in its settings file; a new one holds the defaults. FixWindowsNames: rename in Dropbox by
/// itself the names Windows cannot use.</summary>
public sealed record AppSettings(bool FixWindowsNames = false, IReadOnlyDictionary<string, DrivePreference>? Drives = null);
