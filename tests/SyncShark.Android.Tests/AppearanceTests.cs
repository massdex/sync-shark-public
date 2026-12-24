#nullable enable
using System.Reflection;
using Android.App;
using SyncShark.Android.Screens;

namespace SyncShark.Android.Tests;

/// <summary>Theme and status icons live in the host's settings: older choices move there, and a choice that cannot be saved changes nothing.</summary>
internal static class AppearanceTests
{
    internal static async Task Run(Instrumentation runner, Main main, TestHost fixture)
    {
        var context = runner.TargetContext!;
        using var old = context.GetSharedPreferences(nameof(Appearance), FileCreationMode.Private)!;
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
            await new Appearance(context).Save(ThemeMode.Light);
            Check.Require(new Appearance(context) is { Theme: ThemeMode.Light, Badges: StatusIconStyle.Symbol } &&
                fixture.Store.AppSettings is { Theme: ThemeMode.Light, StatusIcons: StatusIconStyle.Symbol }, "a saved theme is shown and keeps the icons");
        }
        finally
        {
            var shown = new Appearance(context);
            shown.Select(theme);
            shown.Select(icons);
        }
    }
}
