using Posted = Android.Service.Notification.StatusBarNotification;
using Toolbar = Google.Android.Material.AppBar.MaterialToolbar;
using Bitmap = Android.Graphics.Bitmap;
using Color = Android.Graphics.Color;
using BitmapDrawable = Android.Graphics.Drawables.BitmapDrawable;
using Icon = Android.Graphics.Drawables.Icon;
using Android.App;
using Android.OS;
using Android.Views.Inspectors;
using Android.Runtime;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Core.Store.AppSettingsEdits;
using SyncShark.Android.Screens;
using SyncShark.Host.Presentation;
using static SyncShark.Android.Tests.StageLimit;

namespace SyncShark.Android.Tests;

/// <summary>Checks the foreground service, its notification and the network policy through the running app.</summary>
internal static class ServiceTests
{
    internal static async Task Network(Context context)
    {
        Check.Require(!SyncService.NotificationsAllowed(true,NotificationImportance.None),"blocked service channel");
        Check.Require(SyncService.NotificationsAllowed(true,NotificationImportance.Low),"quiet channel remains enabled");
        Check.Require(!SyncService.NotificationsAllowed(false,NotificationImportance.Low),"package disabled");
        Check.Require(HealthChecks.RunnerState(false,false,false)==Resource.String.health_network_hold, "held runner");
        Check.Require(HealthChecks.RunnerState(false,false,true)==Resource.String.health_stopped, "stopped runner");
        Check.Require(HealthChecks.RunnerState(true,false,true)==Resource.String.health_paused, "paused runner");
        AccountResult();
        Brands();
        Pill(context);
        Fins(context);
        Check.Require(NetworkPolicy.Evaluate(true, false, true, false) == NetworkPolicy.Decision.WaitingForWifi, "cellular held");
        Check.Require(NetworkPolicy.Evaluate(true, false, true, true) == NetworkPolicy.Decision.Allowed, "cellular allowed");
        Check.Require(NetworkPolicy.Evaluate(true, false, false, false) == NetworkPolicy.Decision.Allowed, "Ethernet and Bluetooth tethering are not offline");
        var offline = NetworkPolicy.Evaluate(false, false, false, false);
        Check.Require(offline == NetworkPolicy.Decision.Offline, "offline is not a Wi-Fi hold");
        await using var host = new TestHost(context);
        await host.Open();
        await host.Add("pair");
        await StageLimit.Run("the host applies the network decision", token => SyncService.Hold(context, host.ServiceEndpoint.Host, offline, token).WaitAsync(token));
        await host.Start();
        var pair = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId("pair")));
        var state = PairStateMapper.Map([pair]);
        Check.Require(!pair.Running && state == TrayState.Waiting && PairStateMapper.StateText(state, pair) == "Waiting for internet", "offline hold label");
        await ResumeIgnored(context, host);
        Check.Require(NetworkPolicy.Evaluate(true, true, true, false) == NetworkPolicy.Decision.Allowed, "Wi-Fi takes precedence");
    }

    /// <summary>Mobile data lives in the host's settings: without a screen, the service takes over the choice of an older version and follows each saved one at once. A choice that cannot be saved changes nothing.</summary>
    internal static async Task MobileData(Instrumentation runner)
    {
        var context = runner.TargetContext!;
        var old = Path.Combine(FolderAccess.DataRoot(context), "wifi-only");
        var kept = File.Exists(old) ? File.ReadAllBytes(old) : null;
        await using var host = new TestHost(context);
        await using var restored = new TestHost(context);
        var activity = ServiceActivity.Launch(runner, context);
        async Task Start(TestHost next) {
            await next.Open();
            SyncService.CreateHost = (_, _) => Task.FromResult(next.ServiceEndpoint);
            runner.RunOnMainSync(() => SyncService.Open(activity));
            Check.Require(await StageLimit.Run("service with its settings", token => SyncService.Api.WaitAsync(token)) != null, nameof(SyncService.Api));
        }
        Task<bool> Told() => StageLimit.Run("the host's mobile data choice", token => {
            Task<bool> told = null!;
            runner.RunOnMainSync(() => told = NetworkPolicy.MobileData(context));
            return told.WaitAsync(token);
        });
        // The signal on which the service evaluates the network again must find mobile data allowed.
        async Task Allows(Func<Task> act, string step) {
            var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var signal = new NetworkChanges(() => { if (NetworkPolicy.AllowsMobileData(context)) heard.TrySetResult(); });
            signal.Register(context);
            try {
                await act();
                await StageLimit.Run(step, token => heard.Task.WaitAsync(token));
            } finally { context.UnregisterReceiver(signal); }
        }
        string Saved(TestHost of) => Path.Combine(of.Disk.State, ResourceNames.SettingsFile);
        try {
            File.Delete(old);
            var policies = UpdateCheckTests.Results(nameof(NetworkPolicy));
            await Allows(() => Start(host), "network evaluated once the host has told its choice");
            Check.Require(policies().First() == ApiResult.Ok + "|" + NetworkPolicy.Decision.Offline, "the service logs the network decision it applied");
            Check.Require(await Told() && NetworkPolicy.AllowsMobileData(context) && host.Store.AppSettings.MobileData == null, "mobile data is on until the user turns it off");
            await StopServiceAndDrain(context);

            File.WriteAllText(old, "");
            await Start(host);
            // Nothing but the service asks for the choice here.
            await StageLimit.Run("older choice moved", async token => {
                while (host.Store.AppSettings.MobileData != false || File.Exists(old)) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
            });
            Check.Require(!await Told() && !NetworkPolicy.AllowsMobileData(context), "the older choice was lost");
            await StopServiceAndDrain(context);
            await Start(host);
            Check.Require(!await Told() && host.Store.AppSettings.MobileData == false, "a restart lost the choice");
            File.Copy(Saved(host), Saved(restored));

            var logged = UpdateCheckTests.Results(nameof(NetworkPolicy.SetMobileData));
            await Allows(async () => {
                await StageLimit.Run("the mobile data choice is saved", token => NetworkPolicy.SetMobileData(context, true).WaitAsync(token));
                Check.Require(NetworkPolicy.AllowsMobileData(context) && host.Store.AppSettings.MobileData == true, "a saved choice does not hold at once");
            }, "network evaluated for the new choice");
            await DeviceSwitch(runner, activity, host, ClientKey.MobileData, () => NetworkPolicy.MobileData(activity), allowed => NetworkPolicy.SetMobileData(activity, allowed),
                allowed => host.Store.AppSettings.MobileData == allowed && NetworkPolicy.AllowsMobileData(activity) == allowed);
            Check.Require(logged() is [var on, var refused, var off] && on == ApiResult.Ok + "|" + true && refused.StartsWith(ApiResult.Failed + "|", StringComparison.Ordinal) &&
                off == ApiResult.Ok + "|" + false, "Each change of the mobile data setting is logged once, a refused one too");

            var pills = UpdateCheckTests.Results(nameof(SyncService.SetMagicCapsule));
            await DeviceSwitch(runner, activity, host, ClientKey.MagicCapsule, SyncService.MagicCapsule, SyncService.SetMagicCapsule,
                shown => host.Store.AppSettings.MagicCapsule == (shown ? null : (bool?)false));
            Check.Require(pills() is [var keptPill, var hidden] && keptPill.StartsWith(ApiResult.Failed + "|", StringComparison.Ordinal) && hidden == ApiResult.Ok + "|" + false,
                "Each change of the pill setting is logged once, a refused one too");
            await StageLimit.Run("the mobile data choice is saved", token => NetworkPolicy.SetMobileData(context, true).WaitAsync(token));
            await StopServiceAndDrain(context);
            await Start(host);
            Check.Require(!await StageLimit.Run("the host's pill choice", token => {
                Task<bool> shown = null!;
                runner.RunOnMainSync(() => shown = SyncService.MagicCapsule());
                return shown.WaitAsync(token);
            }), "a restart lost the pill choice");
            await StopServiceAndDrain(context);
            await Start(restored);
            Check.Require(!await Told() && !NetworkPolicy.AllowsMobileData(context), "a restored settings file did not bring its choice back");
            await RestoredChoice(runner, context, restored, Told, Allows);
            await StopServiceAndDrain(context);
            await RestoreHeld(runner, context, Start);

            // Without a host nobody answers.
            await StopServiceAndDrain(context);
            var unanswered = UpdateCheckTests.Results(nameof(NetworkPolicy.MobileData));
            // A kept failure would answer the second question without a line, and would stop every later save.
            for (var questions = 1; questions <= 2; questions++) {
                try { await Told(); throw new InvalidDataException("a choice was told without a host"); }
                catch (System.ComponentModel.WarningException) { }
                Check.Require(unanswered().Length == questions && unanswered().All(line => line.StartsWith(ApiResult.Failed + "|", StringComparison.Ordinal)),
                    "each question about mobile data that failed is not in the log once: " + string.Join(" / ", unanswered()));
            }
            Check.Require(!NetworkPolicy.AllowsMobileData(context), "mobile data is allowed without an answer");
        } finally {
            runner.RunOnMainSync(activity.Finish);
            try { await StopServiceAndDrain(context); }
            finally { if (kept == null) File.Delete(old); else File.WriteAllBytes(old, kept); }
        }
    }

    // A copy restored while the service runs: its choice holds without a restart, and none is known while the restore still adds pairs.
    private static async Task RestoredChoice(Instrumentation runner, Context context, TestHost host, Func<Task<bool>> told, Func<Func<Task>, string, Task> allows)
    {
        var copies = new Dictionary<bool, string>();
        foreach (var allowed in new[] { true, false }) {
            await StageLimit.Run("the mobile data choice is saved", token => NetworkPolicy.SetMobileData(context, allowed).WaitAsync(token));
            await host.Call("settings.save", new BackupSave(copies[allowed] = Path.Combine(host.Disk.State, allowed + ".json")));
        }
        async Task Restore(bool allowed) {
            var known = true;
            await Restored(runner, context, async () => {
                await RestoreCopy(host, copies[allowed]);
                known = NetworkPolicy.AllowsMobileData(context);
                return true;
            });
            Check.Require(!known, "mobile data was allowed before the restored choice was known");
            Check.Require(await told() == allowed && NetworkPolicy.AllowsMobileData(context) == allowed && host.Store.AppSettings.MobileData == allowed, $"the restored choice {allowed} waits for a restart");
        }
        await allows(() => Restore(true), "network evaluated for the restored choice");
        await Restore(false);
        try { await Restored(runner, context, () => throw new IOException()); }
        catch (IOException) { }
        Check.Require(!await told(), "a restore that failed left the choice unknown");
    }

    private static async Task RestoreCopy(TestHost host, string path)
    {
        var reply = await SettingsCopyTests.Restore(host, path);
        Check.Require(reply.Status == ApiResult.Ok, $"settings.restore: {reply.Status} {reply.Reason}");
    }

    // The screens restore on the main thread.
    private static Task Restored(Instrumentation runner, Context context, Func<Task<bool>> restore) => StageLimit.Run("restore", token => {
        Task restoring = null!;
        runner.RunOnMainSync(() => restoring = NetworkPolicy.Restore(context, restore));
        return restoring.WaitAsync(token);
    });

    /// <summary>On mobile data the running pair stands still before the restore begins, stays so when the copy forbids mobile data, and runs again when it allows it. Notices a restore that begins while the pair still sends.</summary>
    private static async Task RestoreHeld(Instrumentation runner, Context context, Func<TestHost, Task> start)
    {
        await using var host = new TestHost(context);
        await host.Open();
        await host.Add("pair");
        await host.Stop();
        var connectivity = (global::Android.Net.ConnectivityManager)context.GetSystemService(Context.ConnectivityService)!;
        bool On(global::Android.Net.TransportType transport) => connectivity.GetNetworkCapabilities(connectivity.ActiveNetwork)?.HasTransport(transport) == true;
        Task Reached(global::Android.Net.TransportType transport) => StageLimit.Run("network: " + transport, async token => {
            while (!On(transport) || !NetworkPolicy.HasInternet(context)) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
        });
        Task Wifi(bool on) => StageLimit.Run("Wi-Fi on: " + on, token => ServiceRestartTests.SetRadio(runner, "wifi", on, token));
        async Task<PairInfo> Pair(CancellationToken ct = default) => ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId("pair"), ct: ct));
        Task Runs(string step) => StageLimit.Run(step, async token => {
            while (!(await Pair(token)).Running) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
        });
        async Task<PairInfo> Restore(bool allowed) {
            var copy = Path.Combine(host.Disk.State, "held-" + allowed + ".json");
            await host.Call("settings.save", new BackupSave(copy));
            Check.Edit(copy, root => root["mobileData"] = allowed);
            PairInfo before = null!;
            await Restored(runner, context, async () => {
                before = await Pair();
                await RestoreCopy(host, copy);
                return true;
            });
            return before;
        }
        bool Held(PairInfo pair) => !pair.Running && !pair.Definition.Rules.Paused && pair.HoldReason == context.GetString(Resource.String.waiting_for_wifi);
        bool enabled = ServiceRestartTests.WifiEnabled(runner), connected = On(global::Android.Net.TransportType.Wifi);
        try {
            if (enabled) await Wifi(false);
            await Reached(global::Android.Net.TransportType.Cellular);
            await start(host);
            await Runs("pair on mobile data");
            Check.Require(Held(await Restore(false)), "the restore began while the pair could still use mobile data");
            Check.Require(Held(await Pair()) && host.Store.AppSettings.MobileData == false, "the pair runs although the restored choice forbids mobile data");
            if (connected) await ReleaseWaits();
            await Restore(true);
            await Runs("pair let go by the restored choice");
        } finally {
            try { await StopServiceAndDrain(context); }
            finally {
                if (enabled) await Wifi(true);
                if (connected) await Reached(global::Android.Net.TransportType.Wifi);
            }
        }

        // Wi-Fi lets the held pair go while the store cannot be opened. The first wait ends with the network, and the next Wi-Fi finds the store open; the second ends with the store.
        async Task ReleaseWaits() {
            Task Known(string step) => Until(step, () => SyncService.StorageReason == null && SyncService.Status.Items?.Count == 1);
            async Task Waits() {
                await Known("the pair before the store is closed");
                Full(true);
                await Wifi(true);
                await Until("a release that waits for storage", () => SyncService.StorageReason != null);
                await Until("the status of a start in the wait", () => SyncService.Status is { Items: null, State: TrayState.Starting });
            }
            async Task Lost() {
                await Wifi(false);
                await Reached(global::Android.Net.TransportType.Cellular);
                await HeldAgain();
            }
            Task HeldAgain() => StageLimit.Run("pair held for Wi-Fi", async token => {
                while (!Held(await Pair(token))) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
            });
            try {
                await Waits();
                await Wifi(false);
                await Until("the wait ended by the network", () => SyncService.StorageReason == null);
                await Until("the status that could not be read", () => SyncService.Status.Failed);
                Full(false);
                await Wifi(true);
                await Runs("pair let go by an ordinary reconnect");
                await Known("the pair after an ordinary reconnect");
                await Lost();
                await Waits();
                Full(false);
                await Runs("pair let go once the store opens");
                await Known("the pair after the wait");
                await Lost();
            } finally { Full(false); }
        }
    }

    // As in the shared checks of a start without storage: SQLite answers each new connection that the disk is full.
    private delegate int OpenHook(nint db, nint error, nint api);
    [System.Runtime.InteropServices.DllImport("e_sqlite3")] private static extern int sqlite3_auto_extension(OpenHook hook);
    [System.Runtime.InteropServices.DllImport("e_sqlite3")] private static extern int sqlite3_cancel_auto_extension(OpenHook hook);
    private static readonly OpenHook NoSpace = (_, _, _) => SQLitePCL.raw.SQLITE_FULL;
    private static void Full(bool full)
    {
        if (full) Check.Require(sqlite3_auto_extension(NoSpace) == 0, "could not block the store");
        else sqlite3_cancel_auto_extension(NoSpace);
    }

    // Starts with the choice on and leaves it off; holds tells whether the host and its readers have a choice.
    private static async Task DeviceSwitch(Instrumentation runner, Activity activity, TestHost host, ClientKey label, Func<Task<bool>> read, Func<bool, Task> save, Func<bool, bool> holds)
    {
        Exception? failure = null;
        async void Work(Func<Task> work) { try { await work(); } catch (Exception error) { failure = error; } } // Left on the main thread, a failure would end the process.
        Google.Android.Material.MaterialSwitch.MaterialSwitch choice = null!;
        async Task Shows(bool on, string step) => await StageLimit.Run(step, async token => {
            for (var ready = false; !ready; await Task.Yield()) { token.ThrowIfCancellationRequested(); runner.RunOnMainSync(() => ready = choice.Enabled && choice.Checked == on); Check.Require(failure is null or ItemFailedException, step + ": " + failure); }
        });
        runner.RunOnMainSync(() => choice = Settings.DeviceSwitch(activity, label, read, save, Work));
        await Shows(true, "switch with the saved choice");
        var blocked = Directory.CreateDirectory(Path.Combine(host.Disk.State, ResourceNames.SettingsFile + ".new"));
        try {
            runner.RunOnMainSync(() => choice.Checked = false);
            await Shows(true, "switch back after a refused save");
        } finally { blocked.Delete(); }
        Check.Require(failure is ItemFailedException { Cause: TextKey.SettingsSaveFailed } && holds(true),
            "a refused save changed the choice or said nothing");
        runner.RunOnMainSync(() => choice.Checked = false);
        await Shows(false, "switch after a save");
        Check.Require(holds(false), "the switch did not save the choice");
    }

    private static void Brands()
    {
        foreach (var (manufacturer, brand, honor) in new (string?, string?, bool)[] {
            ("HONOR", "HONOR", true), ("honor", null, true), (null, "Honor", true), ("HUAWEI", "HONOR", true),
            ("HUAWEI", "HUAWEI", false), ("HONOR2", "The HONOR", false), ("", null, false), (null, null, false) })
            Check.Require(BatterySetup.MatchesBrand(manufacturer, brand, "HONOR") == honor, $"brand {manufacturer}/{brand}");
    }

    // The entry as the service builds it, for phones and pairs that the emulator does not have.
    private static void Pill(Context context)
    {
        PairInfo Pair(PairActivityKind? kind = null, string? problem = null, bool paused = false) => new(
            new PairDef("id", "pair", "local", "/remote", "provider", "account", new([], []) { Paused = paused }, null, null),
            !paused, "Idle", 0, null, ProblemText: problem, Activity: kind is {} now ? new(now) : null, ObservationAttached: true);
        PairInfo working = Pair(PairActivityKind.Upload), waiting = Pair(PairActivityKind.WaitForDropbox), fault = Pair(problem: "fault"), idle = Pair(), paused = Pair(paused: true);
        var failure = Resource.String.notification_pause_failed;
        foreach (var state in Enum.GetValues<TrayState>())
        foreach (var isHonor in new[] { false, true })
        foreach (var shown in new[] { false, true })
        foreach (var failed in new int?[] { null, failure }) {
            foreach (var (pairs, works) in new (PairInfo[]? Pairs, bool Works)[] {
                (null, false), ([], false), ([idle], false), ([paused], false), ([fault], false), ([waiting, waiting], false), ([Pair(PairActivityKind.Starting)], false),
                ([Pair(PairActivityKind.Upload, "fault")], false), ([working], true), ([fault, working], true), ([waiting, working], true), ([paused, working], true) })
                Check.Require(SyncNotification.Project(state, pairs, failed, isHonor, shown, StatusIconStyle.Combined) ==
                    (state, pairs is { Length: > 0 } ? pairs.All(pair => pair == paused) : (bool?)null, failed, isHonor && shown && works, StatusIconStyle.Combined),
                    $"{state}, HONOR {isHonor}, choice {shown}: {string.Join(", ", pairs?.Select(pair => PairStateMapper.Map([pair]).ToString()) ?? ["no pairs"])}");

            using var notice = SyncNotification.Build(context, SyncNotification.Project(state, [fault, working], failed, isHonor, shown, StatusIconStyle.Combined));
            var pill = isHonor && shown;
            var word = PairStateMapper.StateText(state);
            var extras = notice.Extras!;
            Check.Require(extras.ContainsKey("android.requestPromotedOngoing") == pill && extras.GetBoolean("android.requestPromotedOngoing") == pill &&
                extras.GetString("android.shortCriticalText") == (pill ? "Working" : null) && notice.Category == (pill ? Notification.CategoryService : null) &&
                notice.Visibility == (pill ? NotificationVisibility.Public : NotificationVisibility.Private) && extras.ContainsKey(Notification.ExtraLargeIcon) &&
                extras.GetBoolean(Notification.ExtraShowWhen, true) == !pill, $"request for the pill: {state}, HONOR {isHonor}, choice {shown}");
            Check.Require(extras.GetCharSequence(Notification.ExtraTitle) == context.GetString(Resource.String.app_name) &&
                extras.GetCharSequence(Notification.ExtraText) == (failed == null ? word : word + " · Couldn't pause all pairs") &&
                notice.Actions!.Select(action => action.Title?.ToString()).SequenceEqual(["Pause All", "Quit"]) && notice.ContentIntent != null &&
                notice.ChannelId == SyncService.Channel &&
                notice.Flags.HasFlag(NotificationFlags.OngoingEvent | NotificationFlags.OnlyAlertOnce) && !notice.Flags.HasFlag(NotificationFlags.LocalOnly) && notice.Group == null,
                $"the pill changed the entry itself: {state}, HONOR {isHonor}, choice {shown}");
        }
    }

    private static Bitmap Painted(Context context, Icon? icon) => ((BitmapDrawable)icon!.LoadDrawable(context)!).Bitmap!;

    // The status bar has one white shape for each state, whatever the icon choice; the fin in the shade differs with the state and with the choice.
    private static void Fins(Context context)
    {
        var signs = new List<Bitmap>();
        var fins = new List<Bitmap>();
        foreach (var state in new[] { TrayState.Working, TrayState.Watching, TrayState.NeedsAttention, TrayState.Paused, TrayState.Waiting }) {
            Bitmap? sign = null;
            foreach (var style in Enum.GetValues<StatusIconStyle>()) {
                using var notice = SyncNotification.Build(context, SyncNotification.Project(state, null, null, false, false, style));
                var small = Painted(context, notice.SmallIcon);
                var large = Painted(context, notice.GetLargeIcon());
                Check.Require(small.SameAs(sign ??= small), $"the status bar follows the icon choice: {state}, {style}");
                Check.Require(!fins.Any(fin => fin.SameAs(large)), $"the shade shows the fin of another state or choice: {state}, {style}");
                fins.Add(large);
            }
            Check.Require(!signs.Any(other => other.SameAs(sign)), $"the status bar shows the sign of another state: {state}");
            signs.Add(sign!);
            var pixels = new int[sign!.Width * sign.Height];
            sign.GetPixels(pixels, 0, sign.Width, 0, 0, sign.Width, sign.Height);
            Check.Require(pixels.Contains(Color.White.ToArgb()) && pixels.Contains(Color.Transparent.ToArgb()) &&
                pixels.All(pixel => Color.GetAlphaComponent(pixel) == 0 || (pixel | Color.Black.ToArgb()) == Color.White.ToArgb()), $"not one white shape: {state}");
        }
    }

    private static async Task ResumeIgnored(Context context, TestHost host)
    {
        const string id = "pair";
        var cloud = host.Accounts[id]; var root = host.Definition(id).RemoteRoot;
        Task Apply(NetworkPolicy.Decision policy) => StageLimit.Run("the host applies the network decision", token => SyncService.Hold(context, host.ServiceEndpoint.Host, policy, token).WaitAsync(token));
        IgnoreRule[] rules = [new(IgnoreRule.KindName.FileName, "offline"), new(IgnoreRule.KindName.FileName, "wifi"), new(IgnoreRule.KindName.FileName, "paused")];
        await host.Call("pair.update", new PairUpdate(id, rules));
        byte[] bytes = [7, 8];
        var versions = rules.ToDictionary(r => r, r => cloud.User.Create(root + "/" + r.Value, bytes));
        await Apply(NetworkPolicy.Decision.Allowed); await host.Settle();
        foreach (var policy in new[] { NetworkPolicy.Decision.Offline, NetworkPolicy.Decision.WaitingForWifi, NetworkPolicy.Decision.Allowed }) {
            var rule = rules[0]; var local = Path.Combine(host.Parent, rule.Value);
            Check.Require(host.Definition(id).FirstSyncDone && host.Store.Pairs.RepairOwed(id) == null && !File.Exists(local) &&
                await host.Store.Observed.RemoteCursorAsync(id, default) == cloud.Snapshot(root).Cursor, "Ignored file not behind the saved cursor");
            if (policy == NetworkPolicy.Decision.Allowed) await host.Call("pair.setPaused", new SetPaused(true, id));
            else await Apply(policy);
            var opened = host.Definition(id).Rules.Ignores;
            rules = rules[1..];
            await host.Call("pair.update", PairDraft.IgnoreEdit(id, opened, rules)!);
            if (policy == NetworkPolicy.Decision.WaitingForWifi) {
                await host.Stop(); await host.Open(); await Apply(policy); await host.Start();
            }
            Check.Require(!ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id))).Running && !File.Exists(local) &&
                host.Store.Pairs.RepairOwed(id) is { Requested: true }, "Held removal ran early or lost its request");
            if (policy == NetworkPolicy.Decision.Allowed) await host.Call("pair.setPaused", new SetPaused(false, id));
            else await Apply(NetworkPolicy.Decision.Allowed);
            await host.Settle();
            Check.Require(File.ReadAllBytes(local).SequenceEqual(bytes) && (await cloud.ReadOneAsync(root + "/" + rule.Value, default)).Facts == versions[rule] &&
                host.Store.Pairs.RepairOwed(id) == null && (await host.Store.Notices.NoticeCountsAsync(id, false, default))?.Count == 0, "Resume did not fetch the original file cleanly");
        }
        cloud.Faults.Add(new(nameof(IRemoteReader.ListAsync), 0, 1, FaultKind.ListingFailed));
        await Apply(NetworkPolicy.Decision.Offline); await Apply(NetworkPolicy.Decision.Allowed); await host.Settle();
        Check.Require(cloud.Faults.PendingCount == 1, "Releasing an unchanged pair listed Dropbox again");
    }

    private static void AccountResult()
    {
        int observed=0;
        void Changed() => observed=HealthChecks.LastAccount;
        HealthChecks.AccountChanged+=Changed;
        try {
            HealthChecks.AccountsChecked([]);
            HealthChecks.AccountsChecked([new AccountInfo("example","cached")]);
            Check.Require(observed==Resource.String.health_account_unknown,"cached name is inconclusive");
            HealthChecks.AccountsChecked([new AccountInfo("example",UsedBytes:0,Verified:false)]);
            Check.Require(observed==Resource.String.health_account_failed,"verification failure overrides cached facts");
            HealthChecks.AccountsChecked([new AccountInfo("example",Verified:true)]);
            Check.Require(observed==Resource.String.health_account_ok,"open health receives account completion");
        } finally { HealthChecks.AccountChanged-=Changed; HealthChecks.AccountsChecked(null); }
    }

    internal static async Task Lifecycle(ConvergenceTests runner)
    {
        var context = runner.TargetContext!;
        await using var fixture = new TestHost(context);
        await fixture.Open();
        await ScreensTests.SeedNotice(fixture);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activity = ServiceActivity.Launch(runner, context);
        try
        {
            await runner.Run(nameof(InterruptedStart), () => InterruptedStart(runner, activity));
            SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(fixture.ServiceEndpoint); };
            await runner.Run(nameof(Setup), () => { Setup(runner, activity); return Task.CompletedTask; });
            await runner.Run(nameof(ScreensTests.Picker), () => { ScreensTests.Picker(runner, activity); return Task.CompletedTask; });
            global::SyncShark.Host.HostApi? api = null;
            await runner.Run("service with its host", async () => {
                runner.RunOnMainSync(() => SyncService.Open(activity));
                api = await StageLimit.Run("service endpoint published", token => SyncService.Api.WaitAsync(token));
                Check.Require(api != null, nameof(SyncService.Api));
                var accounts = await StageLimit.Run("account list through service", token => api!.Call(ScreenHost.Method(nameof(AccountList)), new AccountList(), token));
                Check.Require(accounts.IsOk(), nameof(AccountList));
            }, null,
                ("notification of the service", () => Shade(context, TrayState.NeedsAttention, "Resume All")),
                ("host after its screen closes", async () => {
                    runner.RunOnMainSync(activity.Finish);
                    await StageLimit.Run("opening activity destroyed", token => activity.Closed.WaitAsync(token));
                    var info = await StageLimit.Run("host state after activity close", token => api!.Call("host.get", new Empty(), token));
                    Check.Require(info.IsOk() && ScreenHost.Value<HostInfo>(info.Value).State == HostInfo.Ready && !stopped.Task.IsCompleted, nameof(HostInfo.Ready));
                }),
                (nameof(ScreensTests.Overlay), () => ScreensTests.Overlay(runner, fixture)),
                (nameof(ShellNavigationTests.Disconnect), () => ShellNavigationTests.Disconnect(runner, fixture)),
                (nameof(SettingsCopyTests), () => SettingsCopyTests.Run(runner, fixture)),
                (nameof(FolderPickerTests.Picking), () => FolderPickerTests.Picking(runner)));
        }
        finally
        {
            if (!activity.IsFinishing) runner.RunOnMainSync(activity.Finish);
            using var service = new Intent(context, typeof(SyncService));
            if (context.StopService(service))
            {
                await StageLimit.Run("host stopped by service destroy", token => stopped.Task.WaitAsync(token));
                Check.Require(await StageLimit.Run("endpoint cleared after stop", token => SyncService.Api.WaitAsync(token)) == null, nameof(SyncService.Api));
            }
        }
        Check.Require(stopped.Task.IsCompletedSuccessfully, nameof(SyncService.OnDestroy));
    }

    // No host runs: a command that cannot be sent is logged once, a read is not.
    internal static async Task Unsent()
    {
        string pause = ScreenHost.Method(Cli.Shared.CommandKeys.Pause), list = ScreenHost.Method(Cli.Shared.CommandKeys.PairsList);
        Func<string[]> commands = UpdateCheckTests.Results(pause), reads = UpdateCheckTests.Results(list);
        async Task Refused(Func<ScreenHost, Task> send)
        {
            try { await StageLimit.Run("a request without a host", token => send(new ScreenHost(token))); }
            catch (System.ComponentModel.WarningException) { return; }
            throw new InvalidDataException("a request without a host was answered");
        }
        // When no service has run yet, the endpoint is still open and only the limit ends the wait.
        var bound = await StageLimit.Run("a command bound to an ended host", token => new ScreenHost(token).Bind<SetPaused>(pause)(new SetPaused(true)));
        Check.Require(bound.Status == ApiResult.Stale, "a command bound to an ended host is stale");
        await Refused(host => host.Request(pause, new SetPaused(true)));
        await Refused(host => host.Request(list, new PageFrom()));
        Check.Require(commands().SequenceEqual([ApiResult.Stale + "|", ApiResult.Unavailable + "|"]) && reads().Length == 0, "a command that was not sent is not logged once: " + string.Join(" / ", commands().Concat(reads())));
    }

    internal static async Task StatusPages(int count)
    {
        var status = new SyncStatus();
        var rows = Enumerable.Range(0, count).Select(i => new PairInfo(
            new PairDef(i.ToString(), "pair", "local", "/remote", "provider", "account", new([], []), null, null),
            true, "Idle", 0, null, ObservationAttached: true)).ToArray();
        var live = rows.ToDictionary(p => p.Definition.Id, _ => new PairLiveStatus("Acting", true, new(PairActivityKind.Upload)));
        var pages = new List<bool>();
        var states = new List<TrayState>();
        var wakes = new Queue<Wake>([
            new(2, null, false) { LastStatusChange = 1, LivePairs = live },
            new(3, null, false) { LastStatusChange = 1, LivePairs = [] },
            new(4, null, false) { LastStatusChange = 1 },
            new(6, null, false) { LastStatusChange = 5, LivePairs = live }
        ]);
        using var stop = new CancellationTokenSource();
        var host = new ScreenHost(stop.Token, (_, input, _, _) => {
            object Reply() {
                if (input is Empty) return new HostInfo("host", 1, [], HostInfo.Ready, null, 1);
                if (input is PageFrom page) {
                    pages.Add(page.DefinitionOnly);
                    return new Page<PairInfo>(page.DefinitionOnly ? rows.Select(p => p with { Notices = null }).ToArray() : rows, null);
                }
                var watch = (Watch)input;
                Check.Require(watch.FollowActivity == true && watch.Generation == status.Generation, "watch cursor");
                states.Add(status.State);
                if (wakes.TryDequeue(out var wake)) return wake;
                stop.Cancel();
                throw new System.OperationCanceledException(stop.Token);
            }
            return Task.FromResult(new ApiResult(ApiResult.Ok, Reply()));
        });
        await StageLimit.Run("the status is followed", token => status.Observe(host, stop.Token).WaitAsync(token));
        Check.Require(pages.SequenceEqual([false, true, false]) && status.Generation == 6 &&
            states.SequenceEqual([TrayState.Watching, TrayState.Working, TrayState.Off, TrayState.Watching, TrayState.Watching]),
            "full pages only at startup and coarse changes; omitted delta alone reads light pages");
    }

    private static Posted? Foreground(Context context) => ((NotificationManager)context.GetSystemService(Context.NotificationService)!)
        .GetActiveNotifications()!.SingleOrDefault(n => n.Notification!.Flags.HasFlag(NotificationFlags.ForegroundService));

    private static Task<Posted> Shade(Context context, TrayState state, string? command, string? failure = null) =>
        StageLimit.Run<Posted>($"notification: {state} / {command} / {failure}", async token => {
            var word = PairStateMapper.StateText(state);
            var collapsed = failure == null ? word : $"{word} · {failure}";
            var expanded = failure == null ? null : $"{word}\n{failure}";
            while (true) {
                token.ThrowIfCancellationRequested();
                var posted = Foreground(context);
                if (posted?.Notification is {} notice && notice.Extras?.GetCharSequence(Notification.ExtraText) == collapsed &&
                    notice.Extras.GetCharSequence(Notification.ExtraBigText) == expanded &&
                    notice.Extras.GetCharSequence(Notification.ExtraSubText) == null) {
                    var labels = notice.Actions?.Select(a => a.Title?.ToString()).ToArray() ?? [];
                    if (labels.SequenceEqual(command == null ? ["Quit"] : new[] { command, "Quit" })) {
                        Check.Require(notice.ContentIntent != null &&
                            notice.Actions!.All(a => a.ActionIntent != null) && notice.ChannelId == SyncService.Channel &&
                            notice.Flags.HasFlag(NotificationFlags.OnlyAlertOnce), "quiet actionable foreground entry");
                        return posted;
                    }
                }
                await Task.Yield();
            }
        });

    internal static async Task NotificationControls(Instrumentation runner, Context context)
    {
        var answered = BatterySetup.Marker(context);
        var kept = File.Exists(answered) ? File.ReadAllBytes(answered) : null;
        await using var host = new TestHost(context);
        var walking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await host.Open(observer => new InterruptedWalk(observer, (_, token) => {
            walking.TrySetResult(); return release.Task.WaitAsync(token);
        }));
        await host.Add("first", "/first");
        await host.Add("second", "/second");
        await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync(["second"], true, token));
        File.WriteAllText(Path.Combine(host.Parent, "sample"), "data");
        var activity = Opened(runner, context, host);
        try {
            // The app's own note that the first-run setup was answered: the setup would take the focus from Main.
            File.WriteAllText(answered, "");
            await StageLimit.Run("initial walk", token => walking.Task.WaitAsync(token));
            runner.RunOnMainSync(activity.FinishAndRemoveTask);
            await StageLimit.Run("no screen", token => activity.Closed.WaitAsync(token));
            await Shade(context, TrayState.Working, "Pause All");
            release.TrySetResult();
            var watching = await Shade(context, TrayState.Watching, "Pause All");
            await AllPairs(context, host, watching);
            await NotificationTask(runner, context, host);
        } finally {
            release.TrySetResult();
            try {
                if (!activity.IsFinishing) runner.RunOnMainSync(activity.Finish);
                await StopServiceAndDrain(context);
            } finally { if (kept == null) File.Delete(answered); else File.WriteAllBytes(answered, kept); }
        }
    }

    // The screen that opened a service with this host.
    private static ServiceActivity Opened(Instrumentation runner, Context context, TestHost host)
    {
        SyncService.CreateHost = (_, _) => Task.FromResult(host.ServiceEndpoint);
        var activity = ServiceActivity.Launch(runner, context);
        runner.RunOnMainSync(() => SyncService.Open(activity));
        return activity;
    }

    private static async Task StopServiceAndDrain(Context context)
    {
        using var service = new Intent(context, typeof(SyncService));
        if (!context.StopService(service)) return;
        // A stop during the start ends the endpoint that the start still owes; a later one ends a new endpoint.
        await StageLimit.Run("drain test service", async token => {
            while (await SyncService.Api.WaitAsync(token) != null) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
        });
    }

    /// <summary>A pair that cannot start when all are resumed is paused again with its reason, and Resume All is offered again. Notices a pair left on without a runner, a lost reason, and a Repair.</summary>
    internal static async Task RefusedResume(Instrumentation runner, Context context)
    {
        await using var host = new TestHost(context);
        // The runner cannot start after the setting is saved.
        await host.Open(_ => throw new ItemFailedException("fixture", TextKey.RequestFailed, null));
        await host.Add("pair");
        await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync(["pair"], true, token));
        var activity = Opened(runner, context, host);
        try {
            var paused = await Shade(context, TrayState.Paused, "Resume All");
            paused.Notification!.Actions!.First().ActionIntent!.Send();
            var refused = await Shade(context, TrayState.NeedsAttention, "Resume All");
            var pair = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId("pair")));
            Check.Require(paused.Id == refused.Id && pair is { Running: false, Definition: { Rules.Paused: true, LastError: nameof(TextKey.RequestFailed) } } &&
                pair.ProblemText == Text.Get(TextKey.RequestFailed) && host.RepairCount(LogLine.InProgressOutcome) == 0,
                $"a refused Resume: paused {pair.Definition.Rules.Paused}, {pair.Definition.LastError}, {pair.ProblemText}");
        } finally {
            runner.RunOnMainSync(activity.FinishAndRemoveTask);
            await StopServiceAndDrain(context);
        }
    }

    /// <summary>All pairs are paused, but the end of one runner cannot be confirmed: the notification says so and shows what was saved. Notices an unknown outcome shown as done or as failed.</summary>
    internal static async Task UnconfirmedPause(Instrumentation runner, Context context)
    {
        await using var host = new TestHost(context);
        var refusing = false;
        await host.Open(observer => new UnconfirmedEnd(observer, () => refusing));
        await host.Add("pair");
        var activity = Opened(runner, context, host);
        try {
            var watching = await Shade(context, TrayState.Watching, "Pause All");
            refusing = true;
            watching.Notification!.Actions!.First().ActionIntent!.Send();
            var paused = await Shade(context, TrayState.Paused, "Resume All", "Couldn’t confirm that all pairs were paused");
            Check.Require(paused.Id == watching.Id && host.Definition("pair").Rules.Paused, "a Pause without a confirmed end lost what was saved");
        } finally {
            refusing = false;
            runner.RunOnMainSync(activity.FinishAndRemoveTask);
            await StopServiceAndDrain(context);
        }
    }

    // Lets go of the pair, and then reports an outcome that nobody knows.
    private sealed class UnconfirmedEnd(ILocalObserver inner, Func<bool> refusing) : PassedOn(inner)
    {
        public override void Detach(string id)
        {
            base.Detach(id);
            if (refusing()) throw new ItemFailedException("fixture", TextKey.RequestFailed, null);
        }
    }

    /// <summary>Two taps on Pause: the first waits for a walk to end and the second is refused at once, so the reply of the first comes last. It must not take the message of the second; a restart of the service does.</summary>
    internal static async Task LateReply(Instrumentation runner, Context context)
    {
        const string id = "pair", refused = "Couldn't pause all pairs";
        await using var host = new TestHost(context);
        var walking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Pause waits for the end of the walk. This one ends with the release only, not with the cancellation.
        await host.Open(observer => new InterruptedWalk(observer, (_, _) => { walking.TrySetResult(); return release.Task; }));
        await host.Add(id);
        File.WriteAllText(Path.Combine(host.Parent, "sample"), "data");
        var activity = Opened(runner, context, host);
        try {
            await StageLimit.Run("walk that holds Pause", token => walking.Task.WaitAsync(token));
            var pause = (await Shade(context, TrayState.Working, "Pause All")).Notification!.Actions!.First().ActionIntent!;
            var replies = UpdateCheckTests.Results("PairSetPaused");
            pause.Send();
            await StageLimit.Run("first Pause saved and waiting", async token => {
                while (!host.Definition(id).Rules.Paused) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
            });
            Refuse(host, "not ready");
            runner.RunOnMainSync(SyncService.Status.Refresh);
            await Shade(context, TrayState.Refused, null);
            pause.Send();
            await Shade(context, TrayState.Refused, null, refused);
            release.SetResult();
            await StageLimit.Run("reply of the first Pause", async token => {
                while (replies().Length < 2) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
            });
            Check.Require(replies() is [var second, var first] && second.StartsWith(ApiResult.NotReady + "|", StringComparison.Ordinal) &&
                first.StartsWith(ApiResult.Ok + "|", StringComparison.Ordinal), "the first Pause did not answer last: " + string.Join(", ", replies()));
            // The next status keeps the message, unless the late reply took it.
            Refuse(host, null);
            runner.RunOnMainSync(SyncService.Status.Refresh);
            await Shade(context, TrayState.Paused, "Resume All", refused);

            await StopServiceAndDrain(context);
            await host.Open();
            runner.RunOnMainSync(() => SyncService.Open(activity));
            await Shade(context, TrayState.Paused, "Resume All");
        } finally {
            release.TrySetResult();
            runner.RunOnMainSync(activity.FinishAndRemoveTask);
            await StopServiceAndDrain(context);
        }
    }

    // A host with a refusal answers no command but its state; null makes it ready again.
    private static void Refuse(TestHost host, string? refusal) =>
        host.ServiceEndpoint.Host.Attach(host.Store, refusal, Path.Combine(host.Disk.State, "fixture.db"), host.Disk.State, () => { });

    private static async Task Denied(Context context, TestHost host, Posted before, TrayState state, string label, string failure)
    {
        var repairs = host.RepairCount(LogLine.InProgressOutcome);
        var blocked = Directory.CreateDirectory(Path.Combine(host.Disk.State, ResourceNames.SettingsFile + ".new"));
        try {
            before.Notification!.Actions!.First().ActionIntent!.Send();
            var failed = await Shade(context, state, label, failure);
            Check.Require(failed.Id == before.Id && host.RepairCount(LogLine.InProgressOutcome) == repairs,
                "a denied command changed the foreground entry or started Repair");
        } finally { blocked.Delete(); }
    }

    private static async Task AllPairs(Context context, TestHost host, Posted watching)
    {
        await Denied(context, host, watching, TrayState.Watching, "Pause All", "Couldn't pause all pairs");
        var pause = watching.Notification!.Actions!.First().ActionIntent!;
        pause.Send();
        var paused = await Shade(context, TrayState.Paused, "Resume All");
        foreach (var id in host.Accounts.Keys) {
            var pair = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id)));
            Check.Require(pair.Definition.Rules.Paused && !pair.Running, "Pause all stopped both runners");
        }
        await Replay(host, pause);
        Check.Require(host.Accounts.Keys.All(id => host.Definition(id).Rules.Paused), "replayed Pause resumed a pair");
        await Denied(context, host, paused, TrayState.Paused, "Resume All", "Couldn't resume all pairs");
        var resume = paused.Notification!.Actions!.First().ActionIntent!;
        resume.Send();
        var resumed = await Shade(context, TrayState.Watching, "Pause All");
        await host.Settle();
        Check.Require(host.Accounts.Keys.All(id => !host.Definition(id).Rules.Paused) && resumed.Id == watching.Id,
            "Resume all includes individually paused pairs and updates one notification");
        // A runner restart can walk the local root; replaying Resume must not restart it again.
        var settled = host.RepairCount(LogLine.InProgressOutcome);
        await Replay(host, resume);
        await host.Settle();
        Check.Require(host.RepairCount(LogLine.InProgressOutcome) == settled &&
            (await Shade(context, TrayState.Watching, "Pause All")).PostTime == resumed.PostTime,
            "explicit Resume replay restarted sync or reposted unchanged status");
    }

    // Even an idempotent accepted command advances the host generation. Wait for actual dispatch before asserting.
    private static async Task Replay(TestHost host, PendingIntent command)
    {
        var before = ScreenHost.Value<HostInfo>(await host.Call("host.get", new Empty()));
        command.Send();
        await StageLimit.Run("replayed command reached host", token => host.ServiceEndpoint.Api.Call("host.watch", new Watch(before.Generation), token));
    }

    private static async Task NotificationTask(Instrumentation runner, Context context, TestHost host)
    {
        var endpoint = SyncService.Api;
        var notice = (await Shade(context, TrayState.Watching, "Pause All")).Notification!;
        var main = await UiWait.Opened<Main>(runner, () => notice.ContentIntent!.Send());
        var lookup = new TaskCompletionSource<ApiResult>();
        try {
            await UiWait.Rendered(runner, main, () => main.HasWindowFocus && main.Pairs.Count == host.Accounts.Count);
            runner.RunOnMainSync(() => {
                main.Navigation.SelectedItemId = Resource.Id.tab_pairs;
                Check.Require(main.MoveTaskToBack(true), "background Main");
            });
            await UiWait.Rendered(runner, main, () => !main.HasWindowFocus);
            await BackgroundRecovery(runner, main, host, notice.ContentIntent!);
            Check.Require(SyncService.Api == endpoint && main.Navigation.SelectedItemId == Resource.Id.tab_pairs, "tap replaced task or host");
            await NotificationBurst(runner, main, host);
            await IconChoice(runner, main);
            runner.RunOnMainSync(() => main.MoveTaskToBack(true));
            await UiWait.Rendered(runner, main, () => !main.HasWindowFocus);
            await QuitDuringMove(runner, context, host, notice.Actions!.Last().ActionIntent!, lookup);
        } finally {
            // The list of actions belongs to the whole app: a check that fails leaves neither its move nor the waiting items to the next test.
            lookup.TrySetCanceled();
            runner.RunOnMainSync(() => { FilesJobs.All.RemoveAll(action => action.Account == "account"); FilesJobs.Waiting = null; });
            // Left open after a failed check, this Main would only come forward where the next test opens its own.
            if (!main.IsFinishing) runner.RunOnMainSync(main.FinishAndRemoveTask);
        }
    }

    private static async Task QuitDuringMove(Instrumentation runner, Context context, TestHost host, PendingIntent quit, TaskCompletionSource<ApiResult> lookup)
    {
        var endpoint = SyncService.Api;
        var observer = host.Observer!;
        var sent = new List<object>(); var replies = new List<string>();
        // A move whose destination is still being looked up when the user quits, and items that wait for a folder.
        runner.RunOnMainSync(() => {
            FilesJobs.Waiting = ("account", "Account", [new LiveItem("a", "id:a")], false);
            FilesJobs.Start(ClientKey.FilesMove, "account", "Account", new ItemMove("account", [new(new("a", "id:a"), new("A", ""), "a")]),
                async (method, input, token, output) => {
                    sent.Add(input); if (input is ItemStat) return await lookup.Task;
                    var reply = await FilesJobs.Request(method, input, token, output); replies.Add(reply.Status); return reply;
                });
        });
        var quitLog = UpdateCheckTests.Results(nameof(SyncNotificationActions.Quit));
        quit.Send();
        var tasks = (ActivityManager)context.GetSystemService(Context.ActivityService)!;
        await StageLimit.Run("Quit removed task and foreground service", async token => {
            while (tasks.AppTasks!.Count != 0 || Foreground(context) != null || SyncService.Api == endpoint) {
                token.ThrowIfCancellationRequested(); await Task.Yield();
            }
            Check.Require(await SyncService.Api.WaitAsync(token) == null && !observer.CaughtUp("first", observer.Head()), "Quit left sync running");
        });
        Check.Require(quitLog().SequenceEqual([LogLine.Requested + "|"]), "Quit from the notification is logged once");
        var stopped = SyncService.Api;
        quit.Send();
        UiWait.Rest(runner);
        Check.Require(SyncService.Api == stopped && Foreground(context) == null, "stale intent restarted service");
        lookup.SetResult(new(ApiResult.Ok, new ItemMetadata("A", "id:A", null, true, null, null, null)));
        await StageLimit.Run("the end of the action", async token => {
            for (var running = true; running; await Task.Yield()) {
                token.ThrowIfCancellationRequested(); runner.RunOnMainSync(() => running = FilesJobs.All.Single().Job.Running);
            }
        });
        runner.RunOnMainSync(() => {
            var action = FilesJobs.All.Single();
            Check.Require(action.Totals == ClientText.Format(ClientKey.FilesActionTotals, ClientText.Get(ClientKey.FilesMove), 0, 1, 0, 0) &&
                action.Problems == ClientText.Format(ClientKey.FilesProblem, "a", context.GetString(Resource.String.host_unavailable)) && sent.Count == 2, "an action after Quit does not say why nothing was sent: " + action.Totals);
        });
        await host.Open();
        using var launch = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var reopened = UiWait.Start<Main>(runner, launch);
        try {
            await UiWait.Rendered(runner, reopened, () => reopened.Pairs.Count == host.Accounts.Count && reopened.Pairs.All(p => !p.Definition.Rules.Paused));
            Check.Require(await StageLimit.Run("reopened endpoint", token => SyncService.Api.WaitAsync(token)) == host.ServiceEndpoint.Api, "reopen lost the endpoint");
            // Retry sends an action from before the restart to the service that runs now; the fixture's host does not know its account.
            FileJob job = null!;
            runner.RunOnMainSync(() => {
                job = FilesJobs.All.Single().Job;
                Check.Require(FilesJobs.Waiting != null && job.CanRetry, "Quit took the waiting items or Retry away");
                _ = job.Run();
            });
            await UiWait.Rendered(runner, reopened, () => !job.Running, "the end of the retry");
            Check.Require(replies is [ApiResult.NotReady, not ApiResult.NotReady] && sent.Count == 3, "Retry did not reach the running service: " + string.Join("|", replies));
        } finally { runner.RunOnMainSync(reopened.FinishAndRemoveTask); }
    }

    private static async Task BackgroundRecovery(Instrumentation runner, Main main, TestHost host, PendingIntent tap)
    {
        var engine = host.ServiceEndpoint.Host;
        Refuse(host, "not ready");
        await StageLimit.Run("the host holds or lets go", token => engine.SetRunnersHeldAsync(true, token).WaitAsync(token));
        await Shade(main, TrayState.Unreachable, null);
        Refuse(host, null);
        await StageLimit.Run("the host holds or lets go", token => engine.SetRunnersHeldAsync(false, token).WaitAsync(token));
        tap.Send();
        await UiWait.Rendered(runner, main, () => main.HasWindowFocus && main.FindViewById<Toolbar>(Resource.Id.screen_bar)!.LogoDescription == PairStateMapper.StateText(TrayState.Watching));
        await Shade(main, TrayState.Watching, "Pause All");
    }

    private static async Task NotificationBurst(Instrumentation runner, Main main, TestHost host)
    {
        var engine = host.ServiceEndpoint.Host;
        var watching = await Shade(main, TrayState.Watching, "Pause All");
        // The screen must see both changes even when the shade skips the first one.
        await StageLimit.Run("the host applies the network decision", token => SyncService.Hold(main, engine, NetworkPolicy.Decision.Offline, token).WaitAsync(token));
        await UiWait.Rendered(runner, main, () => main.Snapshot.State == TrayState.Waiting);
        var posts = new List<long?> { watching.PostTime, Foreground(main)?.PostTime };
        await StageLimit.Run("the host holds or lets go", token => engine.SetRunnersHeldAsync(true, token).WaitAsync(token));
        await UiWait.Rendered(runner, main, () => main.Snapshot.State == TrayState.Off);
        posts.Add(Foreground(main)?.PostTime);
        var off = await Shade(main, TrayState.Off, "Pause All");
        posts.Add(off.PostTime);
        // On a slow phone the spacing can end between the changes, and then a post in between is right.
        Check.Require(posts.Zip(posts.Skip(1)).All(pair => pair.Second == pair.First || pair.Second - pair.First >= SyncNotification.PostSpacingMs),
            "status reposted within the spacing: " + string.Join(", ", posts));
        IReadOnlyList<PairInfo>? rows = null;
        runner.RunOnMainSync(() => {
            rows = main.Snapshot.Items;
            SyncService.Status.Refresh();
        });
        await UiWait.Rendered(runner, main, () => main.Snapshot.Items != rows && main.Snapshot.State == TrayState.Off);
        Check.Require(Foreground(main)?.PostTime == off.PostTime, "unchanged held status reposted");
        await StageLimit.Run("the host holds or lets go", token => engine.SetRunnersHeldAsync(false, token).WaitAsync(token));
        await Shade(main, TrayState.Watching, "Pause All");
    }

    // Nothing but the choice changes, and the entry is posted anew with the other fin.
    private static async Task IconChoice(Instrumentation runner, Main main)
    {
        var posted = await Shade(main, TrayState.Watching, "Pause All");
        var before = main.Appearance.Badges;
        try {
            runner.RunOnMainSync(() => main.Appearance.Select(before == StatusIconStyle.Colour ? StatusIconStyle.Combined : StatusIconStyle.Colour));
            await StageLimit.Run("the fin of the new icon choice", async token => {
                while (Foreground(main) is not { } now || now.PostTime == posted.PostTime ||
                       Painted(main, now.Notification!.GetLargeIcon()).SameAs(Painted(main, posted.Notification!.GetLargeIcon()))) {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }
            });
        } finally { runner.RunOnMainSync(() => main.Appearance.Select(before)); }
    }

    // As when Android starts the service again: no screen has read the saved choice, and the host is still opening.
    internal static async Task SavedIcons(Instrumentation runner, Context context)
    {
        await using var host = new TestHost(context);
        await host.Open();
        await StageLimit.Run("the store takes the settings", token => host.Store.SetAppSettingsAsync(false, null, StatusIconStyle.Colour, null, token));
        var shown = typeof(Appearance).GetField("shown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var before = shown.GetValue(null);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = async (_, token) => { await opened.Task.WaitAsync(token); return host.ServiceEndpoint; };
        // Only the style Colour leaves the corner of the sign empty.
        bool Signed(Posted entry)
        {
            var fin = Painted(context, entry.Notification!.GetLargeIcon());
            return Color.GetAlphaComponent(fin.GetPixel(fin.Width * 80 / 100, fin.Height * 94 / 100)) != 0;
        }
        // The first failure is the one to report, and none of them keeps a later step from cleaning up.
        Exception? first = null;
        async Task Step(Func<Task> step) { try { await step(); } catch (Exception error) { first ??= error; } }
        var launch = AppearanceTests.LaunchFile(context, host);
        ServiceActivity? activity = null;
        await Step(async () => {
            activity = ServiceActivity.Launch(runner, context);
            shown.SetValue(null, null);
            runner.RunOnMainSync(() => SyncService.Open(activity));
            Check.Require(Signed(await Shade(context, TrayState.Starting, null)), "the first post has the default fin while the host is held");
            opened.SetResult();
            Check.Require(!Signed(await Shade(context, TrayState.Off, null)), "the saved icon choice does not follow the first post");
        });
        opened.TrySetResult(); // A held host would keep the service from ending.
        if (activity != null) {
            await Step(() => StageLimit.Run("service endpoint published", token => SyncService.Api.WaitAsync(token)));
            await Step(() => Task.Run(() => runner.RunOnMainSync(activity.Finish)));
        }
        await Step(() => StopServiceAndDrain(context));
        await Step(() => Task.Run(() => File.Delete(launch)));
        shown.SetValue(null, before);
        if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
    }

    internal static async Task StartupLabel(Instrumentation runner, Context context, string? refusal, TrayState expected)
    {
        await using var host = new TestHost(context);
        await host.Open();
        Refuse(host, refusal);
        SyncService.CreateHost = (_, _) => Task.FromResult(host.ServiceEndpoint);
        using var launch = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = UiWait.Start<Main>(runner, launch);
        try {
            await Shade(context, expected, null);
            var word = expected == TrayState.Refused ? "Startup refused" : "Off";
            await UiWait.Rendered(runner, main, () => main.FindViewById<Toolbar>(Resource.Id.screen_bar)!.LogoDescription == word);
            if (refusal != null) await UnknownPin(runner, main, host);
        } finally {
            runner.RunOnMainSync(main.Finish);
            await StopServiceAndDrain(context);
        }
        if (refusal == null) foreach (var end in Enum.GetValues<WaitEnd>()) await StorageStart(runner, context, end);
    }

    private enum WaitEnd { Recovered, Stopped, Refused }

    // The host finds its store closed before the service listens. Home and Pairs say so until the wait ends, and the same host goes on.
    // In the case that recovers, Main is in the background when the wait begins and comes back to Pairs.
    private static async Task StorageStart(Instrumentation runner, Context context, WaitEnd end)
    {
        const string reason = "Storage unavailable. Check free space. Retrying.";
        await using var host = new TestHost(context);
        await host.Open();
        await host.Add("pair");
        // The same pair in a database where the app keeps it, so that the host opens it itself.
        var database = ResourceNames.DatabasePath(host.Disk.State);
        var folder = Path.GetDirectoryName(database)!;
        Directory.CreateDirectory(folder);
        await using (var store = await StageLimit.Run("the app's store opens", token => global::SyncShark.Core.Store.Db.OpenAsync(database, host.Disk.Files, token)))
            await StageLimit.Run("the app's store takes the pair", token => store.Pairs.AddAsync(host.Definition("pair"), token));
        await host.Store.DisposeAsync();
        var starts = 0;
        var attach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Tell(Exception? _) { if (SyncService.StorageReason != null) told.TrySetResult(); }
        SyncService.CreateHost = async (stop, token) => {
            Interlocked.Increment(ref starts);
            await attach.Task.WaitAsync(token);
            await host.ServiceEndpoint.Host.AttachAsync(host.Disk.State, stop, token);
            return host.ServiceEndpoint;
        };
        using var launch = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        using var service = new Intent(context, typeof(SyncService));
        Main? main = null;
        bool Says(string text) => main?.Page is {} page && UiWait.Tree(page).OfType<TextView>().Any(view => view.IsShown && view.Text == text);
        bool Retry() => main?.Page?.FindViewById(Resource.Id.retry_pairs)?.IsShown == true;
        try {
            Full(true);
            main = UiWait.Start<Main>(runner, launch);
            if (end == WaitEnd.Recovered) {
                await UiWait.Rendered(runner, main, () => main.Page.IsShown, "Main before it goes to the background");
                runner.RunOnMainSync(() => {
                    SyncService.Status.Changed += Tell;
                    main.Navigation.SelectedItemId = Resource.Id.tab_pairs;
                    Check.Require(main.MoveTaskToBack(true), "background Main");
                });
                await UiWait.Rendered(runner, main, () => !main.Page.IsShown, "Main in the background");
                attach.SetResult();
                await StageLimit.Run("the wait that Main does not hear of", token => told.Task.WaitAsync(token));
                context.StartActivity(launch);
            } else {
                attach.SetResult();
                await UiWait.Rendered(runner, main, () => Says(reason), "the wait on an open Home");
                runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_pairs);
            }
            await UiWait.Rendered(runner, main, () => main.IsPairs && Says(reason) && !Retry(), "the wait on the Pairs page");
            await Shade(context, TrayState.Starting, null);
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home);
            await UiWait.Rendered(runner, main, () => Says(reason) && !Says(main.GetString(Resource.String.loading_pairs)), "the wait on a Home opened meanwhile");
            var pending = SyncService.Api;
            Check.Require(!pending.IsCompleted, "a host that waits for storage was published");
            if (end == WaitEnd.Stopped) {
                Check.Require(context.StopService(service), "stop during the wait");
                Check.Require(await StageLimit.Run("the stopped wait", token => pending.WaitAsync(token)) == null, "a stopped wait published its host");
                await UiWait.Rendered(runner, main, () => Says(ClientText.Get(ClientKey.Unavailable)) && Says(ClientText.Get(ClientKey.Refresh)) && !Says(reason), "Home after the stop");
                Check.Require(SyncService.StorageReason == null, "a stopped service still waits");
            } else if (end == WaitEnd.Refused) {
                File.Delete(Path.Combine(folder, ResourceNames.SettingsFile));
                Full(false);
                await Shade(context, TrayState.Refused, null);
                await UiWait.Rendered(runner, main, () => Says(ClientText.Get(ClientKey.Unavailable)) && !Says(reason), "the refusal in place of the wait");
            } else {
                Full(false);
                await UiWait.Rendered(runner, main, () => main.Pairs.Count == 1 && !Says(reason) && main.Page.FindViewById(Resource.Id.home_headline)?.IsShown == true, "the pairs in place of the wait");
            }
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_pairs);
            await UiWait.Rendered(runner, main, () => main.IsPairs && !Says(reason) && Says("pair") == (end == WaitEnd.Recovered) && Retry() != Says("pair"), "Pairs after the wait");
            Check.Require(starts == 1, "the wait made a second host");
        } finally {
            Full(false);
            try { runner.RunOnMainSync(() => { SyncService.Status.Changed -= Tell; if ((Main.Shown ?? main) is { IsFinishing: false } last) last.Finish(); }); }
            finally { await StopServiceAndDrain(context); }
        }
    }

    /// <summary>A host that could not open its database answers without settings: the Files page does not take that for a pinned head, and its next visit reads the saved choice.</summary>
    private static async Task UnknownPin(Instrumentation runner, Main main, TestHost host)
    {
        async Task Visit(bool pinned, string step)
        {
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_files);
            await UiWait.Rendered(runner, main, () => main.Page?.FindViewById<ImageButton>(Resource.Id.files_pin) is { Enabled: true } pin && pin.Activated == pinned, step);
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home);
        }
        await StageLimit.Run("the store takes the settings", token => host.Store.SetAppSettingsAsync(false, null, null, null, token, pinFilesHeader: false));
        Check.Require(await StageLimit.Run("the refused host answers", async token => await Appearance.Saved().WaitAsync(token) == null && await Appearance.Pinned().WaitAsync(token) == null), "a refused host answered about the pin");
        await Visit(true, "the pin while its choice is unknown");
        Refuse(host, null);
        await host.Start();
        await Visit(false, "the saved choice at the next visit");
    }

    private static async Task InterruptedStart(Instrumentation instrumentation, Activity activity)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new TaskCompletionSource<(global::SyncShark.Host.Host, global::SyncShark.Host.HostApi)>(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = async (_, token) => {
            entered.SetResult();
            return await factory.Task.WaitAsync(token);
        };
        instrumentation.RunOnMainSync(() => SyncService.Open(activity));
        var pending = SyncService.Api;
        await StageLimit.Run("factory entered", token => entered.Task.WaitAsync(token));
        using var intent = new Intent(activity, typeof(SyncService));
        try { await Shade(activity, TrayState.Starting, null); }
        finally { Check.Require(activity.StopService(intent), "stop during factory startup"); }
        Check.Require(await StageLimit.Run("interrupted start settled", token => pending.WaitAsync(token)) == null, "interrupted startup did not publish a host");
    }

    internal static async Task FailedStart(Instrumentation instrumentation, Context context)
    {
        var refused = new IOException(nameof(FailedStart));
        var destroyed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unobserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var intent = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        Main? activity = null;
        try {
            SyncService.AppLog = new PollLog(lines.Enqueue);
            SyncService.CreateHost = async (_, token) => { token.Register(() => destroyed.TrySetResult()); await unobserved.Task.WaitAsync(token); throw refused; };
            activity = UiWait.Start<Main>(instrumentation, intent);
            // The screen's own observation ends before the failure, as when the service is destroyed first: only the service can still tell the screen.
            activity = await ShellNavigationTests.LivingMain(instrumentation, activity, current => current.Page.IsShown, "the page of the opened screen");
            instrumentation.RunOnMainSync(SyncService.Status.Stop);
            unobserved.SetResult();
            try { await StageLimit.Run("failed start reported", token => SyncService.Api.WaitAsync(token)); throw new InvalidDataException("factory failure reported success"); }
            catch (System.ComponentModel.WarningException error) when (error.InnerException == refused) { }
            await UiWait.Rendered(instrumentation, activity, () => activity.Snapshot.Failed);
            Check.Require(lines.Single() == LogLine.Of("Issue", nameof(SyncService), "", "", LogLine.Stopped, refused), "the app log does not explain the failed start");
            await StageLimit.Run("failed start released factory", token => destroyed.Task.WaitAsync(token));
            await RecoverPairs(instrumentation, activity);
        } finally {
            unobserved.TrySetResult(); // A held factory would keep the service from ending.
            // The log that the application opened at its start.
            SyncService.AppLog = global::SyncShark.Host.Host.OpenAppLog(FolderAccess.DataRoot(global::Android.App.Application.Context), default);
            if (activity != null) instrumentation.RunOnMainSync(activity.Finish);
        }
    }

    private static async Task RecoverPairs(Instrumentation runner, Main main)
    {
        runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_pairs);
        LinearLayout page = null!;
        TextView banner = null!;
        runner.RunOnMainSync(() => { page = main.Page; banner = main.FindViewById<TextView>(Resource.Id.screen_message)!; });
        Button? Retry() => page.FindViewById<Button>(Resource.Id.retry_pairs);
        await UiWait.Rendered(runner, main, () => Retry()?.IsShown == true);
        // Entering Pairs clears the previous page's message. Retry still sees the failed endpoint.
        void TryAgain() => Check.Require(Retry()!.PerformClick(), nameof(Resource.Id.retry_pairs));
        runner.RunOnMainSync(TryAgain);
        await UiWait.Rendered(runner, main, () => Retry()!.IsShown && banner.IsShown && banner.Text == main.GetString(Resource.String.host_unavailable));
        runner.RunOnMainSync(TryAgain);
        await UiWait.Rendered(runner, main, () => main.Snapshot.Failed && Retry()!.IsShown && banner.IsShown && banner.Text == main.GetString(Resource.String.host_unavailable));
        await using var recovered = new TestHost(main);
        await recovered.Open();
        await ScreensTests.SeedNotice(recovered);
        using var service = new Intent(main, typeof(SyncService));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(recovered.ServiceEndpoint); };
        try {
            runner.RunOnMainSync(() => { SyncService.Open(main); TryAgain(); });
            await UiWait.Rendered(runner, main, () => main.Snapshot.Items != null && page.FindViewById<TextView>(Resource.Id.pair_name_text)?.Text == "pair");
            var accepted = main.Snapshot.Items;
            runner.RunOnMainSync(() => {
                Check.Require(main.Page == page && !banner.IsShown, "Recovered Pairs retained its host warning");
                main.Message(nameof(RecoverPairs)); SyncService.Status.Refresh();
            });
            await UiWait.Rendered(runner, main, () => main.Snapshot.Items != null && main.Snapshot.Items != accepted);
            runner.RunOnMainSync(() => Check.Require(banner.IsShown && banner.Text == nameof(RecoverPairs), "Snapshot cleared unrelated feedback"));
        } finally {
            if (main.StopService(service)) {
                await StageLimit.Run("recovered service stopped", token => stopped.Task.WaitAsync(token));
                Check.Require(await StageLimit.Run("recovered endpoint closed", token => SyncService.Api.WaitAsync(token)) == null, nameof(SyncService.Api));
            }
        }
    }

    private static void Setup(Instrumentation runner, ServiceActivity activity)
    {
        runner.RunOnMainSync(() => BatterySetup.ShowFirstRun(activity));
        UiWait.Rest(runner);
        runner.RunOnMainSync(() => {
            Check.Require(!File.Exists(BatterySetup.Marker(activity)), "opening setup is not an answer");
            if (OperatingSystem.IsAndroidVersionAtLeast(33) && activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications)
                != global::Android.Content.PM.Permission.Granted) {
                var text = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<TextView>(global::Android.Resource.Id.Message)).Last(v => v?.IsShown == true)!.Text!;
                Check.Require(text == activity.GetString(Resource.String.notification_reason), nameof(BatterySetup.ShowFirstRun));
                ScreensTests.ClickDialog(global::Android.Resource.Id.Button2);
            }
        });
        UiWait.Rest(runner);
        runner.RunOnMainSync(() => {
            var steps = UiWait.Tree(Steps()!).OfType<TextView>().Where(v => v.Id == Resource.Id.row_title).Select(v => v.Text);
            string[] names = [activity.GetString(Resource.String.health_notifications), activity.GetString(Resource.String.health_battery)];
            Check.Require(steps.SequenceEqual(BatterySetup.ManualLaunch ? [.. names, activity.GetString(Resource.String.health_launch)] : names), "the steps of the setup");
            Check.Require(Steps()!.FindViewById(Resource.Id.sheet_close)!.PerformClick(), nameof(Resource.Id.sheet_close));
        });
        UiWait.Rest(runner);
        runner.RunOnMainSync(() => {
            Check.Require(File.Exists(BatterySetup.Marker(activity)), "setup answer persisted");
            BatterySetup.ShowFirstRun(activity);
            Check.Require(Steps() == null && !WindowInspector.GlobalWindowViews.Any(v => v.FindViewById<Button>(global::Android.Resource.Id.Button2)?.IsShown == true), nameof(BatterySetup.ShowFirstRun));
            var power = (PowerManager)activity.GetSystemService(Context.PowerService)!;
            Check.Require(BatterySetup.ShouldWarn(activity) != power.IsIgnoringBatteryOptimizations(activity.PackageName), nameof(BatterySetup.ShouldWarn));
        });

        global::Android.Views.View? Steps() => WindowInspector.GlobalWindowViews.LastOrDefault(v => v.FindViewById<TextView>(Resource.Id.sheet_title) is { IsShown: true } title &&
            title.Text == activity.GetString(Resource.String.background_setup));
    }
}
