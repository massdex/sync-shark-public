using System.Text.Json;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>A backup the user starts: a copy of the committed settings, and the checked read of one. It never opens or changes a store.</summary>
public static class SettingsBackup
{
    /// <summary>Writes the committed settings through to the disk; with no store yet, an empty settings file.</summary>
    public static async Task WriteAsync(Db? store, FileStream output, CancellationToken ct)
    {
        await (store?.Settings ?? SettingsFile.Empty).WriteAsync(output, ct).ConfigureAwait(false);
        output.Flush(true);
    }

    /// <summary>The whole backup, checked before anything is applied: the app settings and each pair's
    /// definition under its saved id. A missing, damaged or newer file throws with its reason.</summary>
    public static async Task<(AppSettings App, IReadOnlyList<PairDef> Pairs)> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            // The chosen file may be the live one, so its replacement is not blocked; a large file of another kind fails at its first bytes.
            await using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var saved = await SettingsFile.ReadAsync(file, path, ct).ConfigureAwait(false);
            var app = saved.App();
            return (app, Checked(app, [.. saved.Pairs.Select(p => p.Value.Pair(p.Key, new([], []) { GlobalIgnores = app.Ignores }))]));
        }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is JsonException or NotSupportedException or ArgumentException) { throw SettingsFile.Unreadable(path, e); }
    }

    /// <summary>The pairs as a settings file holds them: what the user chose, without any sync state they carry. Throws when a drive or the path of an exclusion cannot be used.</summary>
    public static IReadOnlyList<PairDef> Validate(AppSettings app, IReadOnlyList<PairDef> pairs) =>
        [.. Checked(app, pairs).Select(p => PairSettings.Definition(p).Pair(p.Id, new([], []) { GlobalIgnores = app.Ignores }))];

    private static IReadOnlyList<PairDef> Checked(AppSettings app, IReadOnlyList<PairDef> pairs)
    {
        if (app.Ignores == null || app.Ignores.Any(rule => rule?.Value == null) || IgnoreRule.Edit([], null, app.Ignores, out _) != null)
            throw new ArgumentException(nameof(app.Ignores));
        foreach (var drive in app.Drives?.Values ?? []) (drive ?? throw new ArgumentException(nameof(app.Drives))).Validate();
        foreach (var rule in pairs.SelectMany(p => p.Rules.Exclusions)) PathNames.NormalizeInventoryPath(rule.Path);
        return pairs;
    }
}
