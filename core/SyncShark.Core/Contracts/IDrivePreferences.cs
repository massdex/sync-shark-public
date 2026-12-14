namespace SyncShark.Core.Contracts;

/// <summary>Account drive choices in the app settings, whether or not an account has any pairs.</summary>
public interface IDrivePreferences
{
    /// <summary>Saved volume choices by account, when configured.</summary>
    IReadOnlyDictionary<string, DrivePreference>? Drives { get; }
    /// <summary>Saves a preference or removes it when the account drive is disabled.</summary>
    Task SetDriveAsync(string account, DrivePreference? preference, CancellationToken ct);
}
