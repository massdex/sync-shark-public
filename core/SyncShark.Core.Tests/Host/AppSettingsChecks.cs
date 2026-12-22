using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>The host owns the app settings in its store's settings file: a setting made through the CLI is saved there and reported by host.get
/// after a restart; a file that cannot be read refuses the start rather than losing the saved settings.</summary>
internal static class AppSettingsChecks
{
    public static async Task Run()
    {
        await Survives();
        await AppearanceAndRetention();
        await TrimUsesSavedDays();
        await DrivePreferencesSurvive();
        await UnreadableFileRefuses();
        await SettingsWithoutDatabase();
        await SaveMakesNamesDue();
    }

    private static async Task AppearanceAndRetention()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var defaults = SettingsParser.Load();
        Check.Require((await Saved(f)).TrimDays(defaults) == defaults.RecycleBinTrimDays, "Missing retention ignored engine settings");
        await f.Call(0, "settings", "theme", "--choice", "high-contrast");
        await f.Call(0, "settings", "status-icons", "--choice", "symbol");
        await f.Call(0, "settings", "bin-days", "--days", "1");
        await f.Restart();
        var saved = await Saved(f);
        Check.Require(saved is { Theme: ThemeMode.HighContrast, StatusIcons: StatusIconStyle.Symbol, RecycleBinTrimDays: 1 }
            && saved.TrimDays(defaults) == 1, "A CLI setting was lost or ignored after restart");
        using var file = JsonDocument.Parse(await File.ReadAllTextAsync(SettingsFile(f)));
        var root = file.RootElement;
        Check.Require(root.GetProperty("version").GetInt32() == 1 && root.GetProperty("theme").GetString() == "HighContrast"
            && root.GetProperty("statusIcons").GetString() == "Symbol" && root.GetProperty("recycleBinTrimDays").GetInt32() == 1,
            "Settings did not use the shared file names and types");
        foreach (var days in new[] { "0", "-1", "1.2", "text" }) await f.Call(CliSyntax.UsageExitCode, "settings", "bin-days", "--days", days);
        await f.Call(CliSyntax.UsageExitCode, "settings", "theme", "--choice", "symbol");
        await f.Call(CliSyntax.UsageExitCode, "settings", "status-icons", "--choice", "dark");
        var api = new HostApi(f.Host, f.Commands);
        Check.Require((await api.Call("host.setSettings", new { recycleBinTrimDays = 1.5 })).Status == ApiResult.Invalid,
            "A fractional retention period was accepted");
        Check.Require((await api.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Dark, RecycleBinTrimDays: 0))).Status == ApiResult.Invalid
            && await Saved(f) == saved, "Invalid days changed settings");
    }

    private static async Task TrimUsesSavedDays()
    {
        using var pc = new Convergence.PcUser();
        var root = pc.At("bin");
        await using var f = new HostContractChecks.Fixture(wrapLocal: _ => new SyncShark.Core.Act.LocalWrites { RecoveryRoot = root });
        await f.Start();
        await f.Call(0, "settings", "bin-days", "--days", "1");
        var pair = LocalFeed.LocalWalkChecks.Pair(pc.Root);
        var files = f.Host.LocalFiles;
        File.WriteAllText(pc.At("old"), "saved");
        var copy = (await files.Recycle(pair, "old", files.Read(pair, "old")!, default))!.Value;
        var entry = Path.Combine(root, copy.Entry);
        Directory.SetLastWriteTimeUtc(entry, DateTime.UtcNow.AddDays(-2));
        await f.Restart();
        Check.Require(!Directory.Exists(entry), "Startup trim ignored the saved one-day retention");
    }

    private static async Task DrivePreferencesSurvive()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        await f.Call(0, "settings", "fix-names", "--choice", "on");
        await f.Host.Store!.SetDriveAsync("A", new('x', "Documents"), default);
        await f.Host.Store.SetDriveAsync("B", new('Y', "Design"), default);
        await f.Restart();
        var saved = await Saved(f);
        Check.Require(saved.FixWindowsNames && saved.Drives!["A"] == new DrivePreference('X', "Documents"), "A drive setting did not survive restart");
        await f.Host.Store!.SetDriveAsync("A", null, default); await f.Restart();
        Check.Require((await Saved(f)).Drives is {Count:1} other && other.ContainsKey("B"), "Disabling A changed B");
    }

    private static async Task SaveMakesNamesDue()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("A"); var db = f.Host.Store!;
        await NoticeRenameChecks.Seed(db, pair, [("a:b", nameof(TextKey.FailNameForbidden), false)]);
        bool Due() => SyncShark.Core.Store.DueBatch.Read(f.Host.Store!, pair.Id, long.MaxValue - 1, 10, default).Batch.Rows.Any(r => r.Path == "a:b");
        Check.Require(!Due(), "Setup: the names notice was due");
        var file = Path.Combine(f.Folder.FullName, "fix-windows-names.txt");
        await File.WriteAllTextAsync(file, bool.TrueString); await f.Restart();
        Check.Require(!(await Saved(f)).FixWindowsNames && !Due() && File.Exists(file), "Startup imported a legacy choice");
        Check.Require(f.Host.LocalFiles.RootExists(f.Folder.FullName) && !f.Host.LocalFiles.RootExists(file), "Only an existing directory is a root");
        var blocked = Directory.CreateDirectory(SettingsFile(f) + ".new");
        var result = await new HostApi(f.Host, f.Commands).Call("host.setSettings", new HostSettings(true));
        Check.Require(result is { Status: ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed } && result.Reason == Text.Get(TextKey.SettingsSaveFailed)
            && !f.Host.FixWindowsNames && !Due(), "Failed save changed the choice, woke notices or lost its error");
        blocked.Delete(); await f.Restart();
        Check.Require(!f.Host.FixWindowsNames && !Due(), "Restart retried a failed save");
        await f.Call(0, "settings", "fix-names", "--choice", "on");
        Check.Require((await Saved(f)).FixWindowsNames && Due() && await File.ReadAllTextAsync(file) == bool.TrueString,
            "Explicit save did not make the waiting names notice due or touched the legacy file");
    }

    // The setting is made on and off through the CLI, then read back after a restart, which reads only the settings file.
    private static async Task Survives()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var lines = new List<string>();
        global::SyncShark.Host.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Add);
        foreach (var on in new[] { true, false })
        {
            await f.Call(0, "settings", "fix-names", "--choice", on ? "on" : "off");
            Check.Require(!lines.Any(line => line.Contains("\tSaveSettings\t")), "A successful settings save appeared in the pair log");
            await f.Restart();
            Check.Require(File.Exists(SettingsFile(f)) && (await Saved(f)).FixWindowsNames == on, $"settings fix-names {(on ? "on" : "off")} did not survive a restart in the settings file");
        }
    }

    // A settings file that cannot be parsed refuses the start with a message naming it, and is left as it was for the user to repair.
    private static async Task UnreadableFileRefuses()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        await f.Call(0, "settings", "fix-names", "--choice", "on");
        await File.WriteAllTextAsync(SettingsFile(f), "{ not json"); await f.Restart();
        Check.Require(f.Host.Refusal?.Contains(SettingsFile(f), StringComparison.Ordinal) == true && await File.ReadAllTextAsync(SettingsFile(f)) == "{ not json",
            "An unreadable settings file did not refuse the start, or was replaced");
    }

    // Without a database the current settings file still applies; unreadable and unsupported files refuse the start.
    private static async Task SettingsWithoutDatabase()
    {
        foreach (var (text, refused) in new (string? text, bool refused)[] { (null, true), ("{\"version\":2,\"fixWindowsNames\":true}", true), ("{\"fixWindowsNames\":true}", true), ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{}}", false), ("{\"version\":2,\"fixWindowsNames\":false,\"pairs\":{}}", true) })
        {
            var data = Directory.CreateTempSubdirectory();
            try
            {
                var engine = Path.GetDirectoryName(ResourceNames.DatabasePath(data.FullName))!;
                Directory.CreateDirectory(engine);
                var path = Path.Combine(engine, ResourceNames.SettingsFile);
                if (text is null) Directory.CreateDirectory(path); // File.Exists hides this open error.
                else await File.WriteAllTextAsync(path, text);
                var host = new global::SyncShark.Host.Host(_ => throw new NotSupportedException(), new TestDoubles.PortableNames(), (_, _) => throw new NotSupportedException());
                await host.AttachAsync(data.FullName, () => { }, default);
                Check.Require(refused ? host.Refusal?.Contains(ResourceNames.SettingsFile, StringComparison.Ordinal) == true && host.Store == null : host.Refusal == null && host.FixWindowsNames,
                    $"A settings file of {text} with no database was not {(refused ? "refused" : "used")} at start");
                if (refused && text != null) Check.Require(await File.ReadAllTextAsync(path) == text, "Refused settings were overwritten");
                if (host.Store != null) await host.Store.DisposeAsync();
            }
            finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); data.Delete(true); }
        }
    }

    private static string SettingsFile(HostContractChecks.Fixture f) => Path.Combine(f.Folder.FullName, ResourceNames.SettingsFile);

    private static async Task<AppSettings> Saved(HostContractChecks.Fixture f) =>
        (await new HostApi(f.Host, f.Commands).Call(ApiWire.Frame(PipeFrame.Call, new ApiCall(ApiWire.Version, "host.get", JsonSerializer.SerializeToElement(new { }, ApiWire.Json), null)), default)).Value
            is HostInfo { Settings: { } settings } ? settings : throw new InvalidDataException("host.get reported no app settings");
}
