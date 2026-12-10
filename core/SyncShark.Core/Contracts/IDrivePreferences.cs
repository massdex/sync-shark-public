namespace SyncShark.Core.Contracts;

/// <summary>Account drive choices in the app settings, whether or not an account has any pairs.</summary>
public interface IDrivePreferences
{
    IReadOnlyDictionary<string, DrivePreference>? Drives { get; }
    Task SetDriveAsync(string account, DrivePreference? preference, CancellationToken ct);
}
