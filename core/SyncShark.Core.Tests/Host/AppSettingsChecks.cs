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
        await MobileData();
        await PhoneChoice("pinFilesHeader", on => new(PinFilesHeader: on));
        await PhoneChoice("magicCapsule", on => new(MagicCapsule: on));
        await DeviceName();
        await TrimUsesSavedDays();
        await BinLimit();
        await DrivePreferencesSurvive();
        await UnreadableFileRefuses();
        await DamagedDatabaseRefuses();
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
        Check.Require(root.GetProperty("version").GetInt32() == global::SyncShark.Core.Store.SettingsFile.Empty.Version && root.GetProperty("theme").GetString() == "HighContrast"
            && root.GetProperty("statusIcons").GetString() == "Symbol" && root.GetProperty("recycleBinTrimDays").GetInt32() == 1,
            "Settings did not use the shared file names and types");
        foreach (var days in new[] { "0", "-1", "1.2", "text" }) await f.Call(CliSyntax.UsageExitCode, "settings", "bin-days", "--days", days);
        await f.Call(CliSyntax.UsageExitCode, "settings", "theme", "--choice", "symbol");
        await f.Call(CliSyntax.UsageExitCode, "settings", "status-icons", "--choice", "dark");
        var api = new HostApi(f.Host, f.Commands);
        Check.Require((await api.Call("host.setSettings", new { recycleBinTrimDays = 1.5 })).Status == ApiResult.Invalid,
            "A fractional retention period was accepted");
        // Record equality compares the rules list by reference, so compare its entries by value.
        var refused = await api.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Dark, RecycleBinTrimDays: 0));
        var unchanged = await Saved(f);
        Check.Require(refused.Status == ApiResult.Invalid && (unchanged with { Ignores = saved.Ignores }) == saved
            && unchanged.Ignores.SequenceEqual(saved.Ignores), "Invalid days changed settings");
    }

    private static async Task MobileData()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var api = new HostApi(f.Host, f.Commands);
        var route = "host.setSettings";
        Check.Require((await api.Call(route, new HostSettings(Theme: ThemeMode.Dark))).IsOk(), "Could not save a setting without mobile data");
        await f.Restart();
        api = new HostApi(f.Host, f.Commands);
        var reply = await api.Call("host.get", new { });
        Check.Require((await Saved(f)).MobileData is null && reply is { Status: ApiResult.Ok, Value: JsonElement body } &&
            !body.GetProperty("settings").TryGetProperty("mobileData", out _),
            "An older settings file did not reopen with mobileData omitted from the reply");
        foreach (var allowed in new[] { true, false })
        {
            Check.Require((await api.Call(route, new HostSettings(MobileData: allowed))).IsOk() && (await Saved(f)).MobileData == allowed,
                "The settings request did not save and report mobileData");
            Check.Require((await api.Call(route, new { })).IsOk() && (await Saved(f)).MobileData == allowed,
                "Omitting mobileData changed the saved choice");
            var theme = allowed ? ThemeMode.Light : ThemeMode.Dark;
            Check.Require((await api.Call(route, new HostSettings(Theme: theme))).IsOk(), "Could not change the theme");
            await f.Restart();
            api = new HostApi(f.Host, f.Commands);
            Check.Require(await Saved(f) is { } saved && saved.Theme == theme && saved.MobileData == allowed,
                "An unrelated change lost the persisted mobileData value");
        }
        Check.Require((await api.Call(route, new { mobileData = true, unknown = true })).Status == ApiResult.Invalid &&
            (await Saved(f)).MobileData == false, "An unknown field was accepted or changed the saved choice");
        foreach (var wrong in new object[] { "true", 1 })
            Check.Require((await api.Call(route, new { mobileData = wrong })).Status == ApiResult.Invalid && (await Saved(f)).MobileData == false,
                $"mobileData as {wrong.GetType().Name} was accepted or changed the saved choice");
    }

    private static async Task PhoneChoice(string name, Func<bool, HostSettings> change)
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        async Task<bool> Reply(bool? on)
        {
            var reply = await new HostApi(f.Host, f.Commands).Call("host.get", new { });
            return reply is { Status: ApiResult.Ok, Value: JsonElement body } && (body.GetProperty("settings").TryGetProperty(name, out var shown)
                ? shown.GetBoolean() == on : on == null);
        }
        Check.Require(await Reply(null), $"An unset {name} was reported");
        foreach (var on in new[] { false, true })
        {
            Check.Require((await new HostApi(f.Host, f.Commands).Call("host.setSettings", change(on))).IsOk() && await Reply(on),
                $"The settings request did not save and report {name}");
            Check.Require((await new HostApi(f.Host, f.Commands).Call("host.setSettings", new HostSettings(Theme: on ? ThemeMode.Light : ThemeMode.Dark))).IsOk(), "Could not change the theme");
            await f.Restart();
            Check.Require(await Reply(on), $"An unrelated change or a restart lost {name}");
        }
    }

    // The name is saved and read back after a restart; the app's log says that a setting changed, not the name itself.
    private static async Task DeviceName()
    {
        await using (var unnamed = new HostContractChecks.Fixture())
        {
            await unnamed.Start();
            Check.Require((await Info(unnamed)).DeviceName == null, "A system that gives no name was given one");
        }
        await using var f = new HostContractChecks.Fixture(systemDeviceName: "SYSTEM-1");
        Check.Require((await Info(f)).DeviceName == null, "A host that has not read the settings yet answered with a name");
        await f.Start();
        Check.Require(await Info(f) is { Settings.DeviceName: null, DeviceName: "SYSTEM-1" }, "A device that was never renamed reported a chosen name, or not the system's");
        var earlier = f.Host.AppSettings;
        using (LogFiles.OpenApp(f.Folder.FullName))
        {
            await f.Call(0, "settings", "device-name", "--name", "Desk by the window");
            Check.Require(f.Host.DeviceName(earlier) == "SYSTEM-1", "The name does not come from the reading of the settings that it was asked for");
            var lines = RunLogChecks.ProcessLines(f.Folder.FullName);
            Check.Require(lines.Count(line => line.Contains("HostSetSettings", StringComparison.Ordinal)) == 1 && !lines.Any(line => line.Contains("Desk", StringComparison.Ordinal)),
                "A new device name was not logged once, or its text was: " + string.Join(" | ", lines));
        }
        var refused = await f.Call(CliSyntax.UsageExitCode, "settings", "device-name", "--name", " ");
        Check.Require(refused.Contains(Text.Get(TextKey.DeviceNameRequired), StringComparison.Ordinal), "An empty device name was refused without its reason: " + refused);
        await f.Call(0, "settings", "theme", "--choice", "dark");
        await f.Restart();
        Check.Require(await Info(f) is { Settings.DeviceName: "Desk by the window", DeviceName: "Desk by the window" }, "A refused name, another setting or a restart changed the device name");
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

    // An unset limit is the default and is not reported; no limit is a number of its own. What a request does not name stays.
    private static async Task BinLimit()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        Task<ApiResult> Send(object change) => new HostApi(f.Host, f.Commands).Call("host.setSettings", change);
        async Task<int?> Reported() => (await new HostApi(f.Host, f.Commands).Call("host.get", new { })).Value is JsonElement body &&
            body.GetProperty("settings").TryGetProperty("recycleBinMaxGigabytes", out var limit) ? limit.GetInt32() : null;
        Check.Require(await Reported() == null, "An unset limit was reported");
        var defaults = SettingsParser.Load();
        Check.Require(new AppSettings().BinGigabytes(defaults) == defaults.RecycleBinMaxGigabytes && new AppSettings(RecycleBinMaxGigabytes: 250).BinGigabytes(defaults) == 250 &&
            new AppSettings(RecycleBinMaxGigabytes: 0).BinGigabytes(defaults) == 0, "The default, a number of gigabytes or no limit gave other gigabytes");
        Check.Require(new AppSettings().BinLimit(defaults) == 100_000_000_000 && new AppSettings(RecycleBinMaxGigabytes: 250).BinLimit(defaults) == 250_000_000_000 &&
            new AppSettings(RecycleBinMaxGigabytes: 0).BinLimit(defaults) == null, "The default, a number of gigabytes or no limit gave other bytes");
        foreach (var limit in new[] { 250, 0 })
        {
            Check.Require((await Send(new { recycleBinMaxGigabytes = limit })).IsOk() && (await Send(new { recycleBinTrimDays = 7 })).IsOk(), $"The limit {limit} or the days were not saved");
            await f.Restart();
            Check.Require(await Reported() == limit && (await Saved(f)).RecycleBinTrimDays == 7, $"The limit {limit} did not survive a change of the days and a restart");
        }
        foreach (var wrong in new object[] { -1, 1.5, "5" })
            Check.Require((await Send(new { recycleBinMaxGigabytes = wrong })).Status == ApiResult.Invalid && await Reported() == 0, $"The limit {wrong} was accepted");
        foreach (var (word, limit) in new[] { ("250", 250), ("none", 0) })
        {
            await f.Call(0, "settings", "bin-limit", "--gigabytes", word);
            Check.Require(await Reported() == limit && (await Saved(f)).RecycleBinTrimDays == 7, $"The command did not save the limit {word}, or changed the days");
        }
        foreach (var wrong in new[] { "0", "-1", "+1", "1.5", "text", "None", "", "2147483648" })
        {
            await f.Call(CliSyntax.UsageExitCode, "settings", "bin-limit", "--gigabytes", wrong);
            Check.Require(await Reported() == 0, $"The command changed the limit with the wrong word {wrong}");
        }
        await f.Call(CliSyntax.UsageExitCode, "settings", "bin-limit");
    }

    private static async Task DrivePreferencesSurvive()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        await f.Call(0, "settings", "fix-names", "--choice", "on");
        await f.Host.Store!.SetDriveAsync("A", new('x', "Documents"), default);
        await f.Host.Store!.SetDriveAsync("B", new('Y', "Design"), default);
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
        global::SyncShark.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Add);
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

    // The user reads our general sentence; the database's own words are only in the log.
    private static async Task DamagedDatabaseRefuses()
    {
        await using var f = new HostContractChecks.Fixture();
        var path = ResourceNames.DatabasePath(f.Folder.FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "not a database");
        using var log = LogFiles.OpenApp(f.Folder.FullName);
        await f.Host.AttachAsync(f.Folder.FullName, () => { }, default);
        var info = await Info(f);
        Check.Require(f.Host.Store == null && info.State == ApiResult.Refused && info.Reason == Text.Get(TextKey.RequestFailed), $"A damaged database answered {info.State} {info.Reason}");
        Check.Require(RunLogChecks.ProcessLines(f.Folder.FullName).Any(line => line.Contains("SqliteException: ", StringComparison.Ordinal)),
            "The startup log lost the database's reason");
    }

    // Without a database the current settings file still applies; unreadable and unsupported files refuse the start.
    private static async Task SettingsWithoutDatabase()
    {
        foreach (var (text, refused) in new (string? text, bool refused)[] { (null, true), ("{\"version\":2,\"fixWindowsNames\":true}", true), ("{\"fixWindowsNames\":true}", true), ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{}}", false), ("{\"version\":2,\"fixWindowsNames\":true,\"pairs\":{}}", false), ("{\"version\":3,\"fixWindowsNames\":false,\"pairs\":{}}", true) })
        {
            var data = Directory.CreateTempSubdirectory();
            try
            {
                var engine = Path.GetDirectoryName(ResourceNames.DatabasePath(data.FullName))!;
                Directory.CreateDirectory(engine);
                var path = Path.Combine(engine, ResourceNames.SettingsFile);
                if (text is null) Directory.CreateDirectory(path); // File.Exists hides this open error.
                else await File.WriteAllTextAsync(path, text);
                var host = new global::SyncShark.Host.Host(_ => throw new NotSupportedException(), new TestDoubles.PortableNames(), (_, _) => throw new NotSupportedException()) { PublishTopology = _ => { } };
                using var log = LogFiles.OpenApp(data.FullName);
                await host.AttachAsync(data.FullName, () => { }, default);
                Check.Require(refused ? host.Refusal?.Contains(ResourceNames.SettingsFile, StringComparison.Ordinal) == true && host.Store == null : host.Refusal == null && host.FixWindowsNames,
                    $"A settings file of {text} with no database was not {(refused ? "refused" : "used")} at start");
                if (refused && text != null) {
                    Check.Require(await File.ReadAllTextAsync(path) == text, "Refused settings were overwritten");
                    Check.Require(RunLogChecks.ProcessLines(data.FullName).Any(line => line.Contains("JsonException: ", StringComparison.Ordinal)),
                        "The startup log lost the settings reader's reason");
                }
                if (host.Store != null) await host.Store.DisposeAsync();
            }
            finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); data.Delete(true); }
        }
    }

    private static string SettingsFile(HostContractChecks.Fixture f) => Path.Combine(f.Folder.FullName, ResourceNames.SettingsFile);

    private static async Task<HostInfo> Info(HostContractChecks.Fixture f) =>
        (HostInfo)(await new HostApi(f.Host, f.Commands).Call(ApiWire.CallFrame("host.get", new Empty(), null), default)).Value!;
    private static async Task<AppSettings> Saved(HostContractChecks.Fixture f) =>
        (await Info(f)).Settings ?? throw new InvalidDataException("host.get reported no app settings");
}
