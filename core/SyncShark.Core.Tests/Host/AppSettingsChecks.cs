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
        await DrivePreferencesSurvive();
        await UnreadableFileRefuses();
        await SettingsWithoutDatabase();
        await DesktopFileImported();
        await ImportMakesNamesDue();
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

    // A store from before the host saved the choice, with a names notice waiting for its next observation: importing On makes it due,
    // as turning the setting on does.
    private static async Task ImportMakesNamesDue()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("A"); var db = f.Host.Store!;
        await NoticeRenameChecks.Seed(db, pair, [("a:b", nameof(TextKey.FailNameForbidden), false)]);
        bool Due() => SyncShark.Core.Store.DueBatch.Read(f.Host.Store!, pair.Id, long.MaxValue - 1, 10, default).Batch.Rows.Any(r => r.Path == "a:b");
        Check.Require(!Due(), "Setup: the names notice was due");
        var file = Path.Combine(f.Folder.FullName, "fix-windows-names.txt"); f.DesktopFixNames = file;
        await File.WriteAllTextAsync(file, bool.TrueString); await f.Restart();
        Check.Require((await Saved(f)).FixWindowsNames && Due() && !File.Exists(file), "Importing On did not make the waiting names notice due");
    }

    private static async Task LocalReads(ILocalFiles files, string root, string file)
    {
        foreach (var member in new[] { nameof(ILocalFiles.RootExists), nameof(ILocalFiles.ReadDesktopFixNamesAsync) })
            Check.Require(typeof(ILocalFiles).GetMethod(member) is { IsAbstract: true }, $"The adapter must implement {member}");

        var missing = Path.Combine(root, "missing");
        Check.Require(files.RootExists(root) && !files.RootExists(missing) && !files.RootExists(file),
            "Only an existing directory is a root");
        Check.Require(await files.ReadDesktopFixNamesAsync(file, default) == "invalid", "The choice must be read verbatim");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Check.Require(await files.ReadDesktopFixNamesAsync(missing, cancelled.Token) is null, "An absent choice needs no read");
        try
        {
            await files.ReadDesktopFixNamesAsync(file, cancelled.Token);
            throw new InvalidOperationException("Cancelled legacy read completed");
        }
        catch (OperationCanceledException e) when (e.CancellationToken == cancelled.Token) { }
    }

    // The Desktop's old fix-names file, the latest choice the Desktop made, is taken at start into the settings file, then removed; the
    // saved choice stays after the next restart.
    private static async Task DesktopFileImported()
    {
        await using var f = new HostContractChecks.Fixture();
        var file = Path.Combine(f.Folder.FullName, "fix-windows-names.txt"); f.DesktopFixNames = file;
        await File.WriteAllTextAsync(file, "invalid"); await f.Start();
        Check.Require(!f.Host.FixWindowsNames && await File.ReadAllTextAsync(file) == "invalid", "Invalid legacy choice was consumed");
        await LocalReads(f.Host.LocalFiles, f.Folder.FullName, file);
        var blocked = Directory.CreateDirectory(SettingsFile(f) + ".new");
        var lines = new List<string>();
        global::SyncShark.Host.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Add);
        await File.WriteAllTextAsync(file, bool.TrueString); await f.Restart();
        Check.Require(lines.Any(line => line.Contains("\tSaveSettings\t") && !line.Contains(f.Folder.FullName)) && !File.Exists(SettingsFile(f)) && await File.ReadAllTextAsync(file) == bool.TrueString,
            "A failed settings replacement lost the import source or its diagnostic");
        await f.Host.StopAsync(default);
        blocked.Delete();
        await f.Restart();
        Check.Require((await Saved(f)).FixWindowsNames && !File.Exists(file) && File.Exists(SettingsFile(f)), "The file's choice was not taken into the settings file, or the file stayed");
        await f.Restart();
        Check.Require((await Saved(f)).FixWindowsNames, "The imported choice did not survive a restart");
        await File.WriteAllTextAsync(file, bool.FalseString); await f.Restart();
        Check.Require(!(await Saved(f)).FixWindowsNames && !File.Exists(file), "A file the Desktop wrote later was not taken, or stayed");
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
