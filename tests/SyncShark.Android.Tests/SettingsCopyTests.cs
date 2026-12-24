using System.Text.Json.Nodes;
using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Connections = SyncShark.Dropbox.Connections;

namespace SyncShark.Android.Tests;

/// <summary>Backup and restore on the phone: the shared commands with a file from Windows, and the Backup rows of Settings with the system's file choosers.</summary>
internal static class SettingsCopyTests
{
    private const string Gone = "gone", Windows = "windows", Unsigned = "unsigned";
    private static readonly string Account = Connections.CreateConnectionId("copy-account"), Other = Connections.CreateConnectionId("copy-other");

    /// <summary>The fixture is the host of the running service.</summary>
    internal static async Task Run(Instrumentation runner, TestHost fixture)
    {
        await Commands(runner.TargetContext!);
        await Page(runner, fixture);
    }

    private static Task<ApiResult> Send(TestHost host, BackupRestore request) => host.ServiceEndpoint.Api.Call("settings.restore", request);
    private static RestoreRow[] Rows(ApiResult reply) => (ApiExchange.Optional<Page<RestoreRow>>(reply) ?? throw new InvalidDataException(reply.Status + ": " + reply.ShownReason())).Items.ToArray();

    private static async Task<PairDef[]> Pairs(TestHost host) => ScreenHost.Value<Page<PairInfo>>(await host.Call("pair.list", new PageFrom())).Items.Select(pair => pair.Definition).ToArray();

    // Changes a saved copy as text, for what this phone would not write itself.
    private static void Edit(string path, Action<JsonNode> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        change(root);
        File.WriteAllText(path, root.ToJsonString());
    }

    // One pair of the copy again under another id, with what the change makes of it.
    private static void Another(JsonNode root, string from, string id, Action<JsonNode> change)
    {
        var pair = root["pairs"]![from]!.DeepClone();
        pair["name"] = id;
        change(pair);
        root["pairs"]![id] = pair;
    }

    /// <summary>Saves on one phone and restores on an empty one a copy that Windows has added to: every pair has its own line, a folder is asked for, and nothing that is there already changes.</summary>
    private static async Task Commands(Context context)
    {
        await using var old = new TestHost(context);
        await using var fresh = new TestHost(context);
        await old.Open();
        await old.Add(Account, "/One");
        await old.Store.Pairs.SetPausedAsync([Account], true, default);
        await old.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Dark, MobileData: false, MagicCapsule: false));

        var path = Path.Combine(old.Disk.State, "copy.json");
        await old.Call("settings.save", new BackupSave(path));
        var saved = File.ReadAllBytes(path);
        Check.Require(saved.SequenceEqual(File.ReadAllBytes(Path.Combine(old.Disk.State, ResourceNames.SettingsFile))), "The copy differs from the saved settings");
        await old.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Light));
        await old.Call("settings.save", new BackupSave(path), ApiResult.Failed);
        Check.Require(File.ReadAllBytes(path).SequenceEqual(saved), "A file that was there already was replaced");

        Edit(path, root => {
            root["pairs"]![Account]!["name"] = "one";
            root["pairs"]![Account]!["newFilesOnlineOnly"] = true;
            root["pairs"]![Account]!["dropboxIcon"] = true;
            Another(root, Account, Gone, pair => pair["localRoot"] = Path.Combine(old.Disk.Root, Gone));
            Another(root, Account, Windows, pair => pair["localRoot"] = @"C:\Users\You\Documents");
            Another(root, Account, Unsigned, pair => pair["connectionId"] = Other);
            root["drives"] = new JsonObject { [Account] = new JsonObject { ["letter"] = "X", ["title"] = "Work" } };
        });

        fresh.Accounts[Account] = old.Accounts[Account];
        await fresh.Open();
        await fresh.Start();
        string product = fresh.Disk.State, read = product;
        new Connections().SetConnected(product, ref read, Account, true, "Example account");

        var before = File.Exists(Path.Combine(product, ResourceNames.SettingsFile));
        var preview = await Send(fresh, new(path, Preview: true));
        var listed = Rows(preview);
        var hash = ApiExchange.Optional<Page<RestoreRow>>(preview)!.Next;
        Check.Require(listed.Count(row => row.Pair != null) == 4 && listed.Any(row => row.Pair == Windows && row.Text.Contains(@"C:\Users\You\Documents")) &&
            (await Pairs(fresh)).Length == 0 && File.Exists(Path.Combine(product, ResourceNames.SettingsFile)) == before, "The list left a pair out or changed something");

        var reply = await Send(fresh, new(path, Hash: hash));
        var missing = Text.Get(TextKey.AccountMissing, (TextArg.Account, Other));
        Check.Require(reply.Status == ApiResult.Partial && Rows(reply).Select(row => row.Text).ToHashSet().SetEquals(
            ["one: Pair added", Gone + ": choose a folder before saving.", Windows + ": choose a folder before saving.", Unsigned + ": " + missing]),
            "A pair has no line of its own: " + string.Join('|', Rows(reply).Select(row => row.Text)));
        var added = (await Pairs(fresh)).Single();
        Check.Require(added.Name == "one" && added.LocalRoot == old.Definition(Account).LocalRoot && added.Rules.Paused &&
            added.Rules.FirstSyncs.Single() is { Path: "", Differs: FirstRunPolicy.NewestWins, OneSide: OneSidePolicy.KeepEverything }, "The pair did not come back as it was, with a first sync that keeps everything");
        Check.Require(fresh.Store.AppSettings is { Theme: ThemeMode.Dark, MobileData: false, MagicCapsule: false, Drives.Count: 1 } now && now.Drives[Account] == new DrivePreference('X', "Work"), "A setting of the copy was lost");

        var chosen = Directory.CreateDirectory(Path.Combine(fresh.Disk.Root, "Chosen")).FullName;
        await fresh.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Light));
        Check.Require(Rows(await Send(fresh, new(path, Hash: hash, Pair: Windows, Local: chosen))).Single() is { Status: ApiResult.Ok, Text: Windows + ": Pair added" } &&
            (await Pairs(fresh)).Select(pair => pair.Name).ToHashSet().SetEquals(["one", Windows]) && fresh.Store.AppSettings.Theme == ThemeMode.Light,
            "The chosen folder added more or less than its own pair");
        Check.Require(Rows(await Send(fresh, new(path, Hash: hash))).Single(row => row.Pair == Account).Text == "one: Already paired" &&
            (await Pairs(fresh)).Single(pair => pair.Name == "one") is var kept && kept.Id == added.Id && PairDef.SameValues(kept, added), "A pair that was here already changed");

        await fresh.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Light));
        File.AppendAllText(path, " ");
        var stale = await Send(fresh, new(path, Hash: hash));
        File.WriteAllText(path, "{ not json");
        var refused = await Send(fresh, new(path, Hash: hash));
        Check.Require(stale.Status == ApiResult.Stale && stale.ShownReason() == ClientText.Get(ClientKey.NoticeChanged) &&
            refused.Status == ApiResult.Refused && refused.ShownReason()!.Contains(Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, path), (TextArg.Reason, ""))) &&
            fresh.Store.AppSettings.Theme == ThemeMode.Light && (await Pairs(fresh)).Length == 2, "A changed file, or one that is no backup, was applied or lost its reason");
    }

    /// <summary>The days that the bin keeps files: a number below 1 cannot be saved, one that the host cannot save changes nothing, and a saved one shows in its row.</summary>
    private static async Task BinDays(Instrumentation runner, Main main, TestHost fixture)
    {
        View Row()
        {
            var row = (View)UiWait.Tree(main.Page).OfType<TextView>().Single(view => view.Id == Resource.Id.row_title && view.Text == ClientText.Get(ClientKey.BinDays));
            while (!row.Clickable) row = (View)row.Parent!;
            return row;
        }
        string? Days() => Row().FindViewById<TextView>(Resource.Id.row_detail)!.Text;
        View? Sheet() => WindowInspector.GlobalWindowViews.LastOrDefault(view => view.FindViewById(Resource.Id.editor_input)?.IsShown == true);
        async Task Save(string text)
        {
            await UiWait.Rendered(runner, main, () => main.HasWindowFocus && Row().Enabled, "the saved number of days");
            runner.RunOnMainSync(() => Check.Require(Row().PerformClick(), nameof(ClientKey.BinDays)));
            await UiWait.Rendered(runner, main, () => Sheet() != null, "the question for the days");
            runner.RunOnMainSync(() =>
            {
                var field = Sheet()!.FindViewById<EditText>(Resource.Id.editor_input)!;
                var save = Sheet()!.FindViewById(global::Android.Resource.Id.Button1)!;
                foreach (var wrong in new[] { "", "0" })
                {
                    field.Text = wrong;
                    Check.Require(!save.Enabled && UiWait.Tree(Sheet()!).OfType<TextView>().Any(view => view.Text == ClientText.Get(ClientKey.BinDaysInvalid)), "The bin would keep files for these days: " + wrong);
                }
                field.Text = text;
                Check.Require(save.Enabled && save.PerformClick(), text);
            });
        }
        await UiWait.Rendered(runner, main, () => Days() == fixture.Store.AppSettings.TrimDays(SettingsParser.Load()).ToString(), "the days of the settings");
        var before = Days();
        var blocked = Directory.CreateDirectory(Path.Combine(fixture.Disk.State, ResourceNames.SettingsFile + ".new"));
        try
        {
            await Save("7");
            await UiWait.Rendered(runner, main, () => main.FindViewById<TextView>(Resource.Id.screen_message) is { IsShown: true } said && said.Text == Text.Get(TextKey.SettingsSaveFailed), "why the days were not saved");
            Check.Require(Days() == before && fixture.Store.AppSettings.RecycleBinTrimDays == null, "Days that could not be saved changed");
        }
        finally { blocked.Delete(); }
        await Save("7");
        await UiWait.Rendered(runner, main, () => Days() == "7", "the new days in their row");
        Check.Require(fixture.Store.AppSettings.RecycleBinTrimDays == 7, "The host has other days");
    }

    /// <summary>The Backup rows of Settings. Cancel changes nothing at each step, a failure stays below the rows, and a restored theme shows without a restart.</summary>
    private static async Task Page(Instrumentation runner, TestHost fixture)
    {
        var context = runner.TargetContext!;
        var files = Directory.CreateDirectory(Path.Combine(fixture.Disk.State, "documents")).FullName;
        var document = Path.Combine(files, "chosen.json");
        var folder = Directory.CreateDirectory(Path.Combine(FolderAccess.SharedRoot, "Sync Shark copy " + ResourceNames.NewId())).FullName;
        string product = fixture.Disk.State, read = product;
        var connections = new Connections();
        var before = new Appearance(context).Theme;
        var restored = before == ThemeMode.Dark ? ThemeMode.Light : ThemeMode.Dark;
        fixture.Accounts[Account] = new FakeDropbox(TimeProvider.System);
        fixture.Accounts[Account].User.CreateFolder("/Gone");
        connections.SetConnected(product, ref read, Account, true, "Example account");
        using var intent = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = (Main)runner.StartActivitySync(intent)!;

        IEnumerable<TextView> Texts() => WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<TextView>().Where(view => view.IsShown);
        View? Row(string title) => UiWait.Tree(main.Page).OfType<TextView>().SingleOrDefault(view => view.Id == Resource.Id.row_title && view.Text == title)?.Parent?.Parent as View;
        Task Says(string text) => UiWait.Rendered(runner, main, () => UiWait.Tree(main.Page).OfType<TextView>().Any(view => view.Text == text && view.Visibility == ViewStates.Visible), text);
        // The system's file chooser answers with this document, or is cancelled.
        async Task Choose(string row, string action, string type, string? answer) {
            using var filter = new IntentFilter(action);
            filter.AddDataType(type);
            using var data = new Intent();
            if (answer != null) data.SetData(global::Android.Net.Uri.FromFile(new Java.IO.File(answer)));
            var chooser = runner.AddMonitor(filter, new Instrumentation.ActivityResult(answer == null ? Result.Canceled : Result.Ok, data), true)!;
            try {
                await UiWait.Rendered(runner, main, () => main.HasWindowFocus && Row(row) != null, row);
                runner.RunOnMainSync(() => Check.Require(Row(row)!.PerformClick(), row));
                await UiWait.Rendered(runner, main, () => chooser.Hits == 1, "the system's file chooser");
                runner.WaitForIdleSync();
            } finally { runner.RemoveMonitor(chooser); }
        }
        Task Save(string? answer) => Choose("Save Backup", Intent.ActionCreateDocument, "application/json", answer);
        Task Restore(string? answer) => Choose("Restore", Intent.ActionOpenDocument, "*/*", answer);
        // Waits for the question with this message, answers it and returns its title.
        async Task<string> Answer(Func<string, bool> message, int button) {
            View? sheet = null;
            await UiWait.Rendered(runner, main, () => (sheet = WindowInspector.GlobalWindowViews.LastOrDefault(view =>
                view.FindViewById<TextView>(global::Android.Resource.Id.Message) is { IsShown: true } shown && message(shown.Text!))) != null, "a question");
            var title = "";
            runner.RunOnMainSync(() => {
                title = sheet!.FindViewById<TextView>(Resource.Id.sheet_title)!.Text!;
                Check.Require(sheet.FindViewById(button)!.PerformClick(), title);
            });
            await UiWait.Rendered(runner, main, () => !sheet!.IsAttachedToWindow, "the answered question closes");
            return title;
        }
        const int yes = global::Android.Resource.Id.Button1, no = global::Android.Resource.Id.Button2;
        var live = Path.Combine(product, ResourceNames.SettingsFile);
        bool Listed(string text) => text.Contains("pair: ", StringComparison.Ordinal) && text.Contains(Gone + ": ", StringComparison.Ordinal);
        bool Asked(string text) => text.StartsWith(Gone + ": ", StringComparison.Ordinal);
        try {
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_settings);
            string[] switches = Runtime.BatterySetup.IsHonor ? ["Allow Sync on Mobile Data", "Show sync in the status bar pill"] : ["Allow Sync on Mobile Data"];
            await UiWait.Rendered(runner, main, () => UiWait.Tree(main.Page).OfType<Google.Android.Material.MaterialSwitch.MaterialSwitch>().Select(view => view.Text).SequenceEqual(switches),
                "the switch for the pill on an HONOR phone only");
            await BinDays(runner, main, fixture);
            var saves = UpdateCheckTests.Results(nameof(BackupSave));
            var restores = UpdateCheckTests.Results(nameof(BackupRestore));
            var chosen = UpdateCheckTests.Results(nameof(ClientKey.SaveBackup));
            var opened = UpdateCheckTests.Results(nameof(ClientKey.FilesRestore));
            await Save(null);
            Check.Require(saves().Length == 0, "A cancelled file chooser saved a copy");
            Check.Require(chosen().SequenceEqual([LogLine.Stopped + "|"]), "A cancelled file chooser is logged once");
            File.WriteAllText(document, new string(' ', 100_000)); // a longer file of that name, which the user agreed to replace
            await Save(document);
            await Says("Backup saved to chosen.json");
            Check.Require(File.ReadAllBytes(document).SequenceEqual(File.ReadAllBytes(live)) && saves().Length == 1, "The document is not the saved settings");
            Check.Require(chosen().SequenceEqual([LogLine.Stopped + "|", ApiResult.Ok + "|"]), "The copy in the chosen file is logged once");

            Edit(document, root => {
                Another(root, "pair", Gone, pair => {
                    pair["localRoot"] = Path.Combine(files, Gone); pair["remoteRoot"] = "/Gone"; pair["connectionId"] = Account; pair["paused"] = true;
                });
                root["theme"] = restored == ThemeMode.Dark ? "dark" : "light";
            });
            var untouched = File.ReadAllBytes(live);
            await Restore(null);
            await Restore(document);
            Check.Require(await Answer(Listed, no) == "Restore", "The question before a restore has another title");
            Check.Require(File.ReadAllBytes(live).SequenceEqual(untouched) && restores().Length == 0, "Cancel changed something");
            Check.Require(opened().SequenceEqual([LogLine.Stopped + "|"]), "Only the cancelled chooser is logged, not the answer to the question");

            var other = Path.Combine(files, "photo.jpg");
            File.WriteAllText(other, "no settings");
            await Restore(other);
            await UiWait.Rendered(runner, main, () => Texts().Any(view => view.Text!.StartsWith("The settings file photo.jpg cannot be read: ", StringComparison.Ordinal)), "the reason below the rows");
            Check.Require(File.ReadAllBytes(live).SequenceEqual(untouched), "A file that is no backup changed something");

            await Restore(document);
            await Answer(Listed, yes);
            main = await UiWait.Opened<Main>(runner, async () => Check.Require(await Answer(Asked, no) == "Choose a folder on this phone", "The folder question has another title"));
            await Says("pair: Already paired\n" + Gone + ": Skipped");
            Check.Require(new Appearance(context).Theme == restored && main.Appearance.Theme == restored && (await Pairs(fixture)).All(pair => pair.Name != Gone), "The restored theme waits for a restart, or a skipped pair was added");

            await Restore(document);
            await Answer(Listed, yes);
            await Answer(Asked, yes);
            CheckBox? Tick() => Texts().Where(view => view.Id == Resource.Id.row_title && view.Text == Path.GetFileName(folder))
                .Select(view => { var row = (View)view.Parent!; while (!UiWait.Tree(row).OfType<CheckBox>().Any()) row = (View)row.Parent!; return UiWait.Tree(row).OfType<CheckBox>().Single(); }).SingleOrDefault();
            await UiWait.Rendered(runner, main, () => Tick() != null, "the folder on the phone's page");
            main = await UiWait.Opened<Main>(runner, () => {
                Check.Require(Tick()!.PerformClick(), "tick");
                ScreensTests.ClickDialog(Resource.Id.folder_save);
            });
            await Says("pair: Already paired\n" + Gone + ": Pair added");
            Check.Require((await Pairs(fixture)).Single(pair => pair.Name == Gone) is var added && added.LocalRoot == folder && added.Rules.Paused, "The pair is not in the chosen folder");
            Check.Require(!Directory.EnumerateDirectories(context.CacheDir!.AbsolutePath).Any(path => File.Exists(Path.Combine(path, ResourceNames.SettingsFile))), "A private copy was left behind");
        } finally {
            runner.RunOnMainSync(() => { if (!main.IsFinishing) main.Finish(); });
            new Appearance(context).Select(before);
            connections.SetConnected(product, ref read, Account, false);
            Directory.Delete(folder, true);
        }
    }
}
