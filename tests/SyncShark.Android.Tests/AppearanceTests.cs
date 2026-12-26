using System.Reflection;
using Android.App;
using SyncShark.Android.Screens;

namespace SyncShark.Android.Tests;

/// <summary>Theme and status icons live in the host's settings: older choices move there unless the settings have one, and a choice that cannot be saved changes nothing.</summary>
internal static class AppearanceTests
{
    internal static async Task Run(Instrumentation runner, Main main, TestHost fixture)
    {
        var context = runner.TargetContext!;
        // Not disposed: Android and .NET keep one object for this file, and the open screen still holds it.
        var old = context.GetSharedPreferences(nameof(Appearance), FileCreationMode.Private)!;
        var before = new Appearance(context);
        var (theme, icons) = (before.Theme, before.Badges);
        Check.Require(fixture.Store.AppSettings is { Theme: null, StatusIcons: null }, "the fixture's settings start without a choice");
        try
        {
            old.Edit()!.PutString("Palette", nameof(ThemeMode.Amoled))!.PutString("Mark", nameof(StatusIconStyle.Symbol))!.Commit();
            // As after an update: this process has not shown a choice yet.
            typeof(Appearance).GetField("shown", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);
            runner.RunOnMainSync(() => Check.Require(new Appearance(context) is { Theme: ThemeMode.Amoled, Badges: StatusIconStyle.Symbol }, "an older choice shows at once"));
            await UiWait.Rendered(runner, main, () => !old.Contains("Palette") && !old.Contains("Mark"), "older choices moved");
            Check.Require(fixture.Store.AppSettings is { Theme: ThemeMode.Amoled, StatusIcons: StatusIconStyle.Symbol }, "a moved choice was lost");
            var blocked = Directory.CreateDirectory(Path.Combine(fixture.Disk.State, ResourceNames.SettingsFile + ".new"));
            try
            {
                try { await new Appearance(context).Save(ThemeMode.Light); throw new InvalidDataException("a refused save was reported as done"); }
                catch (ItemFailedException error) when (error.Cause == TextKey.SettingsSaveFailed) { }
            }
            finally { blocked.Delete(); }
            Check.Require(new Appearance(context).Theme == ThemeMode.Amoled && fixture.Store.AppSettings.Theme == ThemeMode.Amoled, "a refused save changed the theme");
            Task saving = null!;
            runner.RunOnMainSync(() => saving = new Appearance(context).Save(ThemeMode.Light));
            await saving;
            Check.Require(new Appearance(context) is { Theme: ThemeMode.Light, Badges: StatusIconStyle.Symbol } &&
                fixture.Store.AppSettings is { Theme: ThemeMode.Light, StatusIcons: StatusIconStyle.Symbol }, "a saved theme is shown and keeps the icons");
            // The file that the app reads before its host runs, with the choices just saved.
            var launch = LaunchFile(context, fixture);
            try
            {
                old.Edit()!.PutString("Palette", nameof(ThemeMode.Amoled))!.PutString("Mark", nameof(StatusIconStyle.Colour))!.Commit();
                typeof(Appearance).GetField("shown", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);
                runner.RunOnMainSync(() => Check.Require(new Appearance(context) is { Theme: ThemeMode.Light, Badges: StatusIconStyle.Symbol }, "an older choice goes before the saved one"));
                await UiWait.Rendered(runner, main, () => !old.Contains("Palette") && !old.Contains("Mark"), "older choices let go");
                Check.Require(new Appearance(context) is { Theme: ThemeMode.Light, Badges: StatusIconStyle.Symbol } &&
                    fixture.Store.AppSettings is { Theme: ThemeMode.Light, StatusIcons: StatusIconStyle.Symbol }, "an older choice replaced the saved one");
            }
            finally { File.Delete(launch); }
        }
        finally
        {
            runner.RunOnMainSync(() => {
                var shown = new Appearance(context);
                shown.Select(theme);
                shown.Select(icons);
            });
        }
        await FilesPageTests.Pin(runner, main, fixture);
        await UiWait.Rendered(runner, main, () => main.HasWindowFocus, "the screen before the pin's own");
    }

    /// <summary>Puts the choices that the host has saved into the file that the app reads before a host runs; the caller deletes it.</summary>
    internal static string LaunchFile(Context context, TestHost host)
    {
        var launch = Path.Combine(Path.GetDirectoryName(ResourceNames.DatabasePath(Storage.FolderAccess.DataRoot(context)))!, ResourceNames.SettingsFile);
        Check.Require(!File.Exists(launch), "the app has settings of its own");
        Directory.CreateDirectory(Path.GetDirectoryName(launch)!);
        File.Copy(Path.Combine(host.Disk.State, ResourceNames.SettingsFile), launch);
        return launch;
    }
}
