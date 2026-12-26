using Android.App;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using Path = System.IO.Path;

namespace SyncShark.Android.Tests;

/// <summary>Fresh-process emulator visual tour; the test host never connects to a real account.</summary>
internal static class ReleaseVisualTests
{
    internal static async Task Tour(Instrumentation runner, string profile)
    {
        var ctx = runner.TargetContext!;
        await using var host = new TestHost(ctx, "visual-fixture");
        MoveDeleteWriter? transfer = null;
        await host.Open(provider: id => (host.Accounts[id], (IRemoteWriter?)transfer ?? host.Accounts[id]));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(host.ServiceEndpoint); };
        var appearance = new Appearance(ctx);
        var original = profile == "dark" ? ThemeMode.Dark : ThemeMode.Light;
        appearance.Select(original);
        File.WriteAllText(BatterySetup.Marker(ctx), "");
        using var launch = new Intent(ctx, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = UiWait.Start<Main>(runner, launch);
        Exception? bodyFailure = null;
        try {
            main = await ShellNavigationTests.LivingMain(runner, main, current => current.HasWindowFocus, "the app in front");
            await new VisualHome(runner, main, profile).EmptyHome();
            foreach (var palette in profile == "large" ? new[] { ThemeMode.Dark, original } : [original]) {
                if (appearance.Theme != palette) {
                    // Recreate restores Home's scroll position, including the last page of the empty capture.
                    runner.RunOnMainSync(() => ((ScrollView)main.Page.Parent!).ScrollTo(0, 0));
                    appearance.Select(palette);
                    runner.RunOnMainSync(main.Recreate);
                    await ShellNavigationTests.ThemedMain(runner, main, palette, current => {
                        main = current;
                        return current.HasWindowFocus && current.Navigation.SelectedItemId == Resource.Id.tab_home;
                    }, "Home in the theme of the pictures");
                }
                var cloud = new FakeDropbox(TimeProvider.System);
                transfer = new(cloud, holdReply:true) { UploadRelease = new(TaskCreationOptions.RunContinuationsAsynchronously) };
                await new VisualHome(runner, main, profile).HomeStates(host, palette, cloud, transfer);
                transfer = null;
            }
            var tour = new VisualTour(runner, main, profile);
            await ScreensTests.SeedNotice(host);
            var sample = await SeedAccount(host);
            await host.Store.Pairs.SetPairErrorAsync(sample.Id,nameof(TextKey.FailRootChanged),default);
            var files = new LogFiles();
            using (var log = new RunLog(files, files.Resolve(host.Disk.State, "pair", ResourceNames.NewId())!, SettingsParser.Load().LogBufferCharacters))
                log.Line(LogLine.Of(nameof(RunEventKind.Effect), nameof(Op.DeleteRemote), VisualTour.Leaf, "", nameof(Side.Remote)));
            runner.RunOnMainSync(SyncService.Status.Refresh);
            await tour.Run();
            await host.Store.Pairs.SetPairErrorAsync(sample.Id,null,default);
            // Keep the original empty selector and Settings evidence before publishing synthetic membership.
            var root = host.Disk.State;
            new Connections().SetConnected(root, ref root, sample.ConnectionId, true, VisualTour.Account);
            await tour.SavedFolder(sample.Id);
            var names = ScreensTests.SeedActivity(host, sample.Id, VisualTour.Leaf);
            main = await tour.ActivityWindows(sample.Id, names, "activity");
            if (profile == "dark") await CapturePalettes(sample.Id, names);
        }
        catch (Exception error) {
            bodyFailure = error;
            throw;
        }
        finally {
            try { await Stop(); }
            catch (Exception cleanup) when (bodyFailure != null) {
                // Cleanup failure must not replace the body's failure, so surface both.
                throw new AggregateException(bodyFailure!, cleanup);
            }
        }

        async Task Stop()
        {
            runner.RunOnMainSync(main.Finish);
            appearance.Select(original);
            using var service = new Intent(ctx, typeof(SyncService));
            if (!ctx.StopService(service)) return;
            using var timeout = new CancellationTokenSource(Check.HangLimit);
            await stopped.Task.WaitAsync(timeout.Token);
            Check.Require(await SyncService.Api.WaitAsync(timeout.Token) == null, "fixture service stopped");
        }

        async Task<VisualTour> OpenPalette(ThemeMode palette)
        {
            appearance.Select(palette);
            var previous = main;
            main = await UiWait.Opened<Main>(runner, () => {
                previous.StartActivity(new Intent(previous, typeof(Main)));
                previous.Finish();
            });
            main = await ShellNavigationTests.LivingMain(runner, main, current => current.HasWindowFocus, $"the app in front in {palette}");
            return new VisualTour(runner, main, profile);
        }

        async Task CapturePalettes(string pair, string[] names)
        {
            foreach (var palette in new[] { ThemeMode.Amoled, ThemeMode.HighContrast }) {
                var themed = await OpenPalette(palette);
                await themed.ThemedPopups(palette);
                if (palette == ThemeMode.HighContrast)
                    main = await themed.ActivityWindows(pair, names, "high-contrast-activity");
            }
        }
    }

    private static async Task<PairDef> SeedAccount(TestHost host)
    {
        await host.Add("samples", "/Samples");
        var sample = host.Definition("samples");
        // TestHost uses the pair ID as the connection key; the account list accepts only provider-format IDs.
        var account = Connections.CreateConnectionId(sample.Id);
        var cloud = host.Accounts[sample.Id];
        host.Accounts[account] = cloud;
        cloud.User.CreateFolder(PathNames.RootedDropboxPath(sample.RemoteRoot, VisualTour.Folder));
        var rules = sample.Rules with { Paused = true, Exclusions = [new(VisualTour.Folder, Kept.Remote)] };
        sample = sample with { ConnectionId = account, Rules = rules };
        await host.Store.Pairs.AcceptRootsAsync(sample, sample.Roots!, rules.FirstSyncs.Single(), default);
        return sample;
    }
}
