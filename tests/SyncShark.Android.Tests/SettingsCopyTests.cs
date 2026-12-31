using System.Text.Json.Nodes;
using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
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

    private static Task<ApiResult> Send(TestHost host, BackupRestore request) => host.Reply("settings.restore", request);
    private static async Task<RestoreList> List(TestHost host, string path) => ApiExchange.Required<RestoreList>(await Send(host, new(path, Preview: true)));
    /// <summary>Restores what the list of this copy holds, as a user confirms it.</summary>
    internal static async Task<ApiResult> Restore(TestHost host, string path, string? pair = null, string? local = null) => await Send(host, new(Listed: await List(host, path), Pair: pair, Local: local));
    private static RestoreRow[] Rows(ApiResult reply) => (ApiExchange.Optional<Page<RestoreRow>>(reply) ?? throw new InvalidDataException(reply.Status + ": " + reply.ShownReason())).Items.ToArray();

    private static async Task<PairDef[]> Pairs(TestHost host) => ScreenHost.Value<Page<PairInfo>>(await host.Call("pair.list", new PageFrom())).Items.Select(pair => pair.Definition).ToArray();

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
        await StageLimit.Run("the store takes the pause", token => old.Store.Pairs.SetPausedAsync([Account], true, token));
        await old.Start(); // Before its start a host refuses every change.
        await old.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Dark, MobileData: false, MagicCapsule: false));

        var path = Path.Combine(old.Disk.State, "copy.json");
        await old.Call("settings.save", new BackupSave(path));
        var saved = File.ReadAllBytes(path);
        Check.Require(saved.SequenceEqual(File.ReadAllBytes(Path.Combine(old.Disk.State, ResourceNames.SettingsFile))), "The copy differs from the saved settings");
        await old.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Light));
        await old.Call("settings.save", new BackupSave(path), ApiResult.Failed);
        Check.Require(File.ReadAllBytes(path).SequenceEqual(saved), "A file that was there already was replaced");

        Check.Edit(path, root => {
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
        var listed = (await List(fresh, path)).Items;
        Check.Require(listed.Count(row => row.Pair != null) == 4 && listed.Any(row => row.Pair == Windows && row.Text.Contains(@"C:\Users\You\Documents")) &&
            (await Pairs(fresh)).Length == 0 && File.Exists(Path.Combine(product, ResourceNames.SettingsFile)) == before, "The list left a pair out or changed something");

        var reply = await Restore(fresh, path);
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
        Check.Require(Rows(await Restore(fresh, path, Windows, chosen)).Single() is { Status: ApiResult.Ok, Text: Windows + ": Pair added" } &&
            (await Pairs(fresh)).Select(pair => pair.Name).ToHashSet().SetEquals(["one", Windows]) && fresh.Store.AppSettings.Theme == ThemeMode.Light,
            "The chosen folder added more or less than its own pair");
        Check.Require(Rows(await Restore(fresh, path)).Single(row => row.Pair == Account).Text == "one: Already paired" &&
            (await Pairs(fresh)).Single(pair => pair.Name == "one") is var kept && kept.Id == added.Id && PairDef.SameValues(kept, added), "A pair that was here already changed");

        await fresh.Call("host.setSettings", new HostSettings(Theme: ThemeMode.Light));
        File.WriteAllText(path, "{ not json");
        var refused = await Send(fresh, new(path, Preview: true));
        Check.Require(refused.Status == ApiResult.Refused && refused.ShownReason() == $"The settings file {path} cannot be read." &&
            fresh.Store.AppSettings.Theme == ThemeMode.Light && (await Pairs(fresh)).Length == 2, "A file that is no backup was applied or lost its reason");
    }

    /// <summary>The days that the bin keeps files: a number below 1 cannot be saved, one that the host cannot save changes nothing, and a saved one shows in its row and in the text, which also says the folder where the bin really is and what removing the app does.</summary>
    private static async Task BinDays(Instrumentation runner, Main main, TestHost fixture)
    {
        View Row(ClientKey key = ClientKey.KeepFilesFor)
        {
            var row = (View)UiWait.Tree(main.Page).OfType<TextView>().Single(view => view.Id == Resource.Id.row_title && view.Text == ClientText.Get(key));
            while (!row.Clickable) row = (View)row.Parent!;
            return row;
        }
        string? Days() => Row().FindViewById<TextView>(Resource.Id.row_detail)!.Text;
        bool Says(string text) => UiWait.Tree(main.Page).OfType<TextView>().Any(view => view.IsShown && view.Text == text);
        bool Shows(int days) => Days() == days + " days" && Says($"Local version history kept for {days} days. Local path: {Path.Combine(Storage.FolderAccess.DataRoot(main), "Recycle Bin")}");
        View? Sheet() => WindowInspector.GlobalWindowViews.LastOrDefault(view => view.FindViewById(Resource.Id.editor_input)?.IsShown == true);
        async Task Save(string text, bool limit = false)
        {
            var key = limit ? ClientKey.MaximumSize : ClientKey.KeepFilesFor;
            await UiWait.Rendered(runner, main, () => main.HasWindowFocus && Row(key).Enabled, key.ToString());
            runner.RunOnMainSync(() => Check.Require(Row(key).PerformClick(), key.ToString()));
            await UiWait.Rendered(runner, main, () => Sheet() != null, "the number sheet");
            runner.RunOnMainSync(() =>
            {
                var field = Sheet()!.FindViewById<EditText>(Resource.Id.editor_input)!;
                var save = Sheet()!.FindViewById(global::Android.Resource.Id.Button1)!;
                foreach (var wrong in new[] { limit ? "2147483648" : "", "0" })
                {
                    field.Text = wrong;
                    Check.Require(!save.Enabled && UiWait.Tree(Sheet()!).OfType<TextView>().Any(view => view.Text == ClientText.Get(limit ? ClientKey.BinLimitInvalid : ClientKey.BinDaysInvalid)), "The bin would accept: " + wrong);
                }
                field.Text = text;
                Check.Require(save.Enabled && save.PerformClick(), text);
            });
        }
        var defaults = SettingsParser.Load();
        var before = fixture.Store.AppSettings.TrimDays(defaults);
        var original = fixture.Store.AppSettings.BinGigabytes(defaults);
        string? Limit() => Row(ClientKey.MaximumSize).FindViewById<TextView>(Resource.Id.row_detail)!.Text;
        await UiWait.Rendered(runner, main, () => Shows(before) && Says(main.GetString(Resource.String.bin_uninstall)), "the days of the settings, the folder and what removing the app does");
        var blocked = Directory.CreateDirectory(Path.Combine(fixture.Disk.State, ResourceNames.SettingsFile + ".new"));
        try
        {
            await Save("7");
            await UiWait.Rendered(runner, main, () => main.FindViewById<TextView>(Resource.Id.screen_message) is { IsShown: true } said && said.Text == Text.Get(TextKey.SettingsSaveFailed), "why the days were not saved");
            Check.Require(Shows(before) && fixture.Store.AppSettings.RecycleBinTrimDays == null, "Days that could not be saved changed");
        }
        finally { blocked.Delete(); }
        try
        {
            await Save("7");
            await UiWait.Rendered(runner, main, () => Shows(7), "the new days in their row and in the text");
            Check.Require(fixture.Store.AppSettings.RecycleBinTrimDays == 7, "The host has other days");
        }
        finally { await fixture.Call("host.setSettings", new HostSettings(RecycleBinTrimDays: before)); }
        try
        {
            await UiWait.Rendered(runner, main, () => Limit() == (original == 0 ? "No limit" : $"{original} GB"), "the saved bin limit");
            await Save("12", limit: true);
            await UiWait.Rendered(runner, main, () => Limit() == "12 GB" && fixture.Store.AppSettings.RecycleBinMaxGigabytes == 12, "the new bin limit");
            await Save("", limit: true);
            await UiWait.Rendered(runner, main, () => Limit() == "No limit" && fixture.Store.AppSettings.RecycleBinMaxGigabytes == 0, "an empty field removes the limit");
        }
        finally { await fixture.Call("host.setSettings", new HostSettings(RecycleBinMaxGigabytes: original)); }
    }

    /// <summary>The Backup rows of Settings. Cancel changes nothing at each step, a failure stays below the rows, and a restored theme shows without a restart.</summary>
    private static async Task Page(Instrumentation runner, TestHost fixture)
    {
        var context = runner.TargetContext!;
        var files = Directory.CreateDirectory(Path.Combine(fixture.Disk.State, "documents")).FullName;
        var document = Path.Combine(files, "chosen.json");
        using var disk = new TestStorage(new SharedStorage(context)); // the folder that the user chooses for the pair
        var folder = disk.Root;
        string product = fixture.Disk.State, read = product;
        var connections = new Connections();
        var before = new Appearance(context).Theme;
        var restored = before == ThemeMode.Dark ? ThemeMode.Light : ThemeMode.Dark;
        fixture.Accounts[Account] = new FakeDropbox(TimeProvider.System);
        fixture.Accounts[Account].User.CreateFolder("/Gone");
        connections.SetConnected(product, ref read, Account, true, "Example account");
        using var intent = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = UiWait.Start<Main>(runner, intent);

        IEnumerable<TextView> Texts() => WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<TextView>().Where(view => view.IsShown);
        View? Row(string title) => UiWait.Tree(main.Page).OfType<TextView>().SingleOrDefault(view => view.Id == Resource.Id.row_title && view.Text == title)?.Parent?.Parent as View;
        Task Says(string text) => UiWait.Rendered(runner, main, () => UiWait.Tree(main.Page).OfType<TextView>().Any(view => view.Text == text && view.Visibility == ViewStates.Visible), text);
        // The system's file chooser answers with this document, or is cancelled. With a tab to leave for, that page is in front before the answer arrives: Android gives it in a later step of the main thread.
        async Task Choose(string row, string action, string type, string? answer, int? leave = null) {
            using var filter = new IntentFilter(action);
            filter.AddDataType(type);
            using var data = new Intent();
            if (answer != null) data.SetData(answer.StartsWith(ContentResolver.SchemeContent, StringComparison.Ordinal) ? global::Android.Net.Uri.Parse(answer) : global::Android.Net.Uri.FromFile(new Java.IO.File(answer)));
            var chooser = runner.AddMonitor(filter, new Instrumentation.ActivityResult(answer == null ? Result.Canceled : Result.Ok, data), true)!;
            try {
                await UiWait.Rendered(runner, main, () => main.HasWindowFocus && Row(row) != null, row);
                runner.RunOnMainSync(() => {
                    Check.Require(Row(row)!.PerformClick(), row);
                    if (leave is { } tab) main.Navigation.SelectedItemId = tab;
                });
                await UiWait.Rendered(runner, main, () => chooser.Hits == 1, "the system's file chooser");
                if (leave == null) UiWait.Rest(runner); // The page of a device can draw its fin without rest.
            } finally { runner.RemoveMonitor(chooser); }
        }
        Task Save(string? answer) => Choose("Save Backup", Intent.ActionCreateDocument, "application/json", answer);
        Task Restore(string? answer, int? leave = null) => Choose("Restore", Intent.ActionOpenDocument, "*/*", answer, leave);
        View? Question(Func<string, bool> message) => WindowInspector.GlobalWindowViews.LastOrDefault(view =>
            view.FindViewById<TextView>(global::Android.Resource.Id.Message) is { IsShown: true } shown && message(shown.Text!));
        // The phone is turned: Android ends the page and builds it again.
        async Task Turn() { var turned = main; main = await UiWait.Opened<Main>(runner, turned.Recreate); }
        // Waits for the question with this message, answers it and returns its title.
        async Task<string> Answer(Func<string, bool> message, int button) {
            View? sheet = null;
            await UiWait.Rendered(runner, main, () => (sheet = Question(message)) != null, "a question");
            var title = "";
            runner.RunOnMainSync(() => {
                title = sheet!.FindViewById<TextView>(Resource.Id.sheet_title)!.Text!;
                Check.Require(sheet.FindViewById(button)!.PerformClick(), title);
            });
            await UiWait.Rendered(runner, main, () => !sheet!.IsAttachedToWindow, "the answered question closes");
            return title;
        }
        int Open(Func<string, bool> message) => WindowInspector.GlobalWindowViews.Count(view => view.FindViewById<TextView>(global::Android.Resource.Id.Message) is { IsShown: true } shown && message(shown.Text!));
        // Every window is logged when it opens, then with the number of files it gave. The log has no name or address.
        string asked = LogLine.Requested + "|", closed = LogLine.Stopped + "|", gave = LogLine.EndedOutcome + "|" + LogLine.OperationCounts(1, 0, 0, 0), done = ApiResult.Ok + "|";
        string[] Copies() => Directory.EnumerateDirectories(context.CacheDir!.AbsolutePath).Where(path => File.Exists(Path.Combine(path, ResourceNames.SettingsFile))).ToArray();
        const int yes = global::Android.Resource.Id.Button1, no = global::Android.Resource.Id.Button2;
        var live = Path.Combine(product, ResourceNames.SettingsFile);
        bool Listed(string text) => text.Contains("pair: ", StringComparison.Ordinal) && text.Contains(Gone + ": ", StringComparison.Ordinal);
        bool Asked(string text) => text.StartsWith(Gone + ": ", StringComparison.Ordinal);
        var busy = typeof(SettingsCopy).GetField("busy", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        try {
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_settings);
            string[] switches = Runtime.BatterySetup.IsHonor ? ["Allow Sync on Mobile Data", "Show sync in Magic Capsule"] : ["Allow Sync on Mobile Data"];
            await UiWait.Rendered(runner, main, () => UiWait.Tree(main.Page).OfType<Google.Android.Material.MaterialSwitch.MaterialSwitch>().Select(view => view.Text).SequenceEqual(switches),
                "the switch for the pill on an HONOR phone only");
            await BinDays(runner, main, fixture);
            // Without a private folder the save fails and says so; that the rows answer again is shown by every choice below.
            var cache = context.CacheDir!.AbsolutePath;
            var usual = File.GetUnixFileMode(cache);
            File.SetUnixFileMode(cache, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                await Save(document);
                await Says(context.GetString(Resource.String.storage_operation_failed));
            }
            finally { File.SetUnixFileMode(cache, usual); }
            var saves = UpdateCheckTests.Results(nameof(BackupSave));
            var restores = UpdateCheckTests.Results(nameof(BackupRestore));
            var chosen = UpdateCheckTests.Results(nameof(ClientKey.SaveBackup));
            var opened = UpdateCheckTests.Results(nameof(ClientKey.FilesRestore));
            await Save(null);
            Check.Require(saves().Length == 0, "A cancelled file chooser saved a copy");
            Check.Require(chosen().SequenceEqual([asked, closed]), "A cancelled file chooser is logged once");
            File.WriteAllText(document, new string(' ', 100_000)); // a longer file of that name, which the user agreed to replace
            await Save(document);
            await Says("Backup saved to chosen.json");
            Check.Require(File.ReadAllBytes(document).SequenceEqual(File.ReadAllBytes(live)) && saves().Length == 1, "The document is not the saved settings");
            Check.Require(chosen().SequenceEqual([asked, closed, asked, gave, done]), "The copy in the chosen file is logged once");

            // A copy that is written is a backup, also when its app does not tell its name; one that breaks off is none. This notices a finished backup
            // that is reported as failed, and a broken one that is reported as saved.
            NamelessDocuments.Folder = files;
            await Save(NamelessDocuments.Address("nameless.json"));
            await Says("Backup saved to nameless.json");
            Check.Require(File.ReadAllBytes(Path.Combine(files, "nameless.json")).SequenceEqual(File.ReadAllBytes(live)), "The copy without a name is not the saved settings");
            await Save(NamelessDocuments.Address(NamelessDocuments.Broken));
            await Says("Couldn’t save the backup. The file you chose may be incomplete.");
            Check.Require(chosen().SequenceEqual([asked, closed, asked, gave, done, asked, gave, done, asked, gave]) &&
                saves().Count(line => line.StartsWith(ApiResult.Failed + "|", StringComparison.Ordinal)) == 1, "Only the copy that broke off is logged as failed");

            var paired = "";
            Check.Edit(document, root => {
                paired = string.Concat(root["pairs"]!.AsObject().Select(pair => pair.Value!["name"]!.GetValue<string>() + ": Already paired\n"));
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
            Check.Require(opened().SequenceEqual([asked, closed, asked, gave]), "The two choosers are logged, not the answer to the question");

            var other = Path.Combine(files, "photo.jpg");
            File.WriteAllText(other, "no settings");
            await Restore(other);
            await UiWait.Rendered(runner, main, () => Texts().Any(view => view.Text == "The settings file photo.jpg cannot be read."), "the reason below the rows");
            Check.Require(File.ReadAllBytes(live).SequenceEqual(untouched), "A file that is no backup changed something");

            // The log names a pair by its id: each time the copy is sent, the pair without a folder is missing once, and a No to its folder question skips it.
            int Sent() => restores().Count(line => line == ApiResult.Missing + "|" + Gone);
            int Skipped() => restores().Count(line => line == LogLine.Stopped + "|" + Gone);
            await Restore(document);
            await Answer(Listed, yes);
            var asking = main;
            main = await UiWait.Opened<Main>(runner, async () => Check.Require(await Answer(Asked, no) == "Choose a folder on this phone", "The folder question has another title"));
            // With another theme Android's library builds the new page a second time and ends the first, so the one that is in front counts.
            await ShellNavigationTests.ThemedMain(runner, asking, restored, current => {
                main = current;
                return current.HasWindowFocus && current.Pairs.Count != 0; // The other device below takes its first pair from this status.
            }, "the page with the restored theme");
            await Says(paired + Gone + ": Skipped");
            Check.Require(new Appearance(context).Theme == restored && main.Appearance.Theme == restored && (await Pairs(fixture)).All(pair => pair.Name != Gone), "The restored theme waits for a restart, or a skipped pair was added");
            Check.Require(Sent() == 1 && Skipped() == 1, "One restore with one skipped pair is not in the log once: " + string.Join(", ", restores()));

            // The page lists the whole storage of the phone, where the folder can stand below the rows that fit.
            View? Folder() => FolderPickerTests.Reach(Path.GetFileName(folder));
            void SaveTicked() {
                Check.Require(InlineTreeTests.Tick(Folder()!).PerformClick(), "tick");
                ScreensTests.ClickDialog(Resource.Id.folder_save);
            }

            // Home or Pairs is in front when the list, and then the first reply, arrives. There the device button could change the source beneath a question, so it waits,
            // with another device chosen and without, and Settings asks it once. Red for a question that opens on these pages, is lost there or is asked twice, and for a restore that a chosen device stops.
            var question = typeof(PhoneChoice).GetField("asking", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            foreach (var away in new[] { false, true }) {
                var far = new FarDevice(runner, main);
                async Task Waited(Func<string, bool> message) {
                    await far.Until(() => question.GetValue(null) != null, "the question has arrived");
                    foreach (var tab in new[] { Resource.Id.tab_home, Resource.Id.tab_pairs }) {
                        far.Tab(tab);
                        far.Do(() => Check.Require(Open(message) == 0 && main.Away != null == away, "A question of the restore stands over " + main.Title));
                    }
                    far.Tab(Resource.Id.tab_settings);
                    await far.Until(() => Question(message) != null, "the question on Settings");
                    far.Do(() => Check.Require(Open(message) == 1, "The question is asked more than once"));
                }
                (int, int, int, int, int) Asks() => (far.Listed, far.Follows.Count, far.Reads.Count, far.Lists.Count, far.Lines.Count);
                try {
                    if (away) far.Do(() => main.Choose(far.Desk));
                    await Restore(document, Resource.Id.tab_home);
                    await Waited(Listed);
                    await fixture.HoldWrites(async () => {
                        await Answer(Listed, yes);
                        far.Tab(Resource.Id.tab_home);
                    });
                    await Waited(Asked);
                    var asks = Asks();
                    if (away) {
                        await Answer(Asked, yes);
                        await far.Until(() => Folder() != null, "the folder page on Settings");
                        await far.Turn(by: () => { far.Do(SaveTicked); return Task.CompletedTask; });
                    }
                    else await far.Turn(by: () => Answer(Asked, no));
                    main = far.Main;
                    await Says(paired + Gone + (away ? ": Pair added" : ": Skipped"));
                    far.Do(() => Check.Require(main.Chosen == (away ? far.Desk : null) && Asks() == asks, "The restore changed the device or asked it for something"));
                } finally {
                    main = far.Main;
                    far.End();
                }
                far.Tab(Resource.Id.tab_settings);
            }
            var here = (await Pairs(fixture)).Single(pair => pair.Name == Gone);
            Check.Require(here.LocalRoot == folder, "The pair is not in the folder that was ticked while the device was chosen");
            await fixture.Call("pair.remove", new global::SyncShark.Cli.Shared.Api.RemovePair(here.Id)); // The next restore asks for its folder again.

            // The phone is turned at each step. This notices a question, a chosen file or a result that ends with its page, a turn that is
            // taken for an answer, and a restore that is sent before the yes or a second time.
            var (sent, skipped) = (Sent(), Skipped());
            var others = Copies();
            await Restore(document);
            await UiWait.Rendered(runner, main, () => Question(Listed) != null, "the question before the turn");
            var copy = Copies().Except(others).Single();
            await Turn();
            await UiWait.Rendered(runner, main, () => Question(Listed) != null, "the question on the turned page");
            Check.Require(Sent() == sent, "The restore was sent before the yes");
            await fixture.HoldWrites(async () => {
                await Answer(Listed, yes);
                await Turn();
                Check.Require(Sent() == sent, "The host had finished before the turn");
            });
            await UiWait.Rendered(runner, main, () => Question(Asked) != null, "the folder question on the page that is there now");
            await Turn();
            await Answer(Asked, yes);
            await UiWait.Rendered(runner, main, () => Folder() != null, "the folder on the phone's page");
            // Would notice a restore that got the page of Files, which has another title and no line about the ticks.
            // That line is above the folders, so the list goes back to its top.
            runner.RunOnMainSync(() => {
                main.Page.FindViewById<ListView>(Resource.Id.folder_children)!.SetSelection(0); InlineTreeTests.Laid(main.Page);
                Check.Require(main.Title == "Choose Phone Folder" && Texts().Any(view => view.Id == Resource.Id.folder_hint && view.Text == ClientText.Get(ClientKey.PickerTick)), "The folder page of a restore changed");
            });
            await Turn();
            await UiWait.Rendered(runner, main, () => Folder() != null, "the folder on the turned phone's page");
            Check.Require(Sent() == sent + 1 && Skipped() == skipped, "A turn sent the restore again or answered a question");
            main = await UiWait.Opened<Main>(runner, SaveTicked);
            await Says(paired + Gone + ": Pair added");
            Check.Require((await Pairs(fixture)).Single(pair => pair.Name == Gone) is var added && added.LocalRoot == folder && added.Rules.Paused, "The pair is not in the chosen folder");
            Check.Require(!Directory.Exists(copy), "The private copy was left behind");
        } finally {
            try {
                // Open questions and the running restore outlive Main. Whatever failed, Settings brings what still waits, and its own Cancel is pressed whatever it says, until the restore has ended.
                await UiWait.Rendered(runner, main, () => {
                    if (busy.GetValue(null) is false) return true;
                    if (Main.Shown is { IsFinishing: false } last) {
                        if (!last.IsSettings) last.Navigation.SelectedItemId = Resource.Id.tab_settings;
                        (WindowInspector.GlobalWindowViews.Select(view => view.FindViewById(no)).LastOrDefault(button => button?.IsShown == true) ?? last.FindViewById(Resource.Id.folder_cancel))?.PerformClick();
                    }
                    return false;
                }, "the end of the restore");
            } finally {
                runner.RunOnMainSync(() => { var last = Main.Shown ?? main; if (!last.IsFinishing) last.Finish(); new Appearance(context).Select(before); });
                // The pair goes before its folder does.
                foreach (var pair in await Pairs(fixture))
                    if (pair.LocalRoot == folder) await StageLimit.Run("the store removes the pair", token => fixture.Store.Pairs.RemoveAsync(pair.Id, token));
                connections.SetConnected(product, ref read, Account, false);
                fixture.Accounts.Remove(Account);
            }
        }
    }
}
