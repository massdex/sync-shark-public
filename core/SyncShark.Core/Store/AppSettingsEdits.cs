namespace SyncShark.Core.Store;

/// <summary>The edits of the app settings and the drive preferences, each one write of the store.</summary>
public static class AppSettingsEdits
{
    /// <summary>Persists or removes a drive preference for one account.</summary>
    public static Task SetDriveAsync(this Db db, string account, DrivePreference? preference, CancellationToken ct) => db.Write(c => {
        preference = preference?.Validate();
        if (c.Settings.Drives?.GetValueOrDefault(account) == preference) return c.Settings;
        var drives = new Dictionary<string, DrivePreference>(c.Settings.Drives ?? new Dictionary<string, DrivePreference>());
        if (preference == null) drives.Remove(account); else drives[account] = preference;
        return c.Settings = c.Settings with { Drives = drives.Count == 0 ? null : drives };
    }, ct);

    /// <summary>Commits app settings with owed scans and newly actionable name notices; a null choice keeps the saved one.</summary>
    public static Task SetAppSettingsAsync(this Db db, bool fixWindowsNames, ThemeMode? theme, StatusIconStyle? statusIcons, int? recycleBinTrimDays,
        CancellationToken ct, IEnumerable<string>? turnedOn = null, bool? mobileData = null, bool? pinFilesHeader = null, bool? magicCapsule = null,
        string? deviceName = null, IReadOnlyList<IgnoreRule>? ignores = null,
        Func<PairDef, PairRules, Func<PendingRepair?>, (PendingRepair? Request, Action? Publish)>? setIgnores = null,
        int? recycleBinMaxGigabytes = null) => db.Write<Action?>(c => {
        var next = c.Settings with { FixWindowsNames = fixWindowsNames, Theme = theme ?? c.Settings.Theme, StatusIcons = statusIcons ?? c.Settings.StatusIcons,
            RecycleBinTrimDays = recycleBinTrimDays ?? c.Settings.RecycleBinTrimDays, MobileData = mobileData ?? c.Settings.MobileData,
            PinFilesHeader = pinFilesHeader ?? c.Settings.PinFilesHeader, MagicCapsule = magicCapsule ?? c.Settings.MagicCapsule,
            DeviceName = deviceName ?? c.Settings.DeviceName, Ignores = ignores ?? c.Settings.Ignores,
            RecycleBinMaxGigabytes = recycleBinMaxGigabytes ?? c.Settings.RecycleBinMaxGigabytes };
        if (next == c.Settings) return null;
        Action? publish = null;
        if (next.Ignores != c.Settings.Ignores)
        {
            ArgumentNullException.ThrowIfNull(setIgnores);
            foreach (var pair in PairStore.Pairs(c, SqlKey.ListPairs))
            {
                ct.ThrowIfCancellationRequested();
                var changed = pair with { Rules = pair.Rules with { GlobalIgnores = next.Ignores } };
                var (request, committed) = setIgnores(changed, pair.Rules, () => PairStore.RepairOwed(c, pair.Id));
                if (request == null) continue;
                PairStore.SetRepairOwed(c, pair.Id, request);
                publish += committed;
            }
        }
        c.Settings = next;
        foreach (var id in turnedOn ?? []) PairStore.NameNoticesDue(c, id);
        return publish;
    }, ct, publish: committed => committed!());
}
