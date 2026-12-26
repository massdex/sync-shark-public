using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using AndroidX.AppCompat.App;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Shows the appearance choices of the host's settings file and maps them to native themes.</summary>
internal sealed class Appearance(Context context)
{
    /// <summary>The themes in the order in which Settings offers them, as on Windows.</summary>
    internal static readonly ThemeMode[] Themes = [ThemeMode.System, ThemeMode.Light, ThemeMode.Dark, ThemeMode.Amoled, ThemeMode.HighContrast];
    // The saved choices as every screen shows them. The screens open before the host does, so the first one reads the file.
    private static (ThemeMode Theme, StatusIconStyle Icons)? shown;
    // The choices on their way to the host, one after another: those of an older version first. A new choice waits for them, so that the new one stays; so does a read of the pin.
    private static Task moving = Task.CompletedTask;
    // Where older versions kept the choices; one that is still here has not reached the settings file.
    private readonly ISharedPreferences old = context.GetSharedPreferences(nameof(Appearance), FileCreationMode.Private)!;
    internal ThemeMode Theme => Shown.Theme;
    internal StatusIconStyle Badges => Shown.Icons;
    /// <summary>The icon style already shown, or the default while no saved choice has been read; reads nothing itself.</summary>
    internal static StatusIconStyle KnownBadges => shown?.Icons ?? StatusIconStyle.Combined;

    internal static int StatusColour(TrayState state) => PairStateMapper.Tone(state) switch
    {
        StatusTone.Good => Resource.Color.mark_watching,
        StatusTone.Working => Resource.Color.mark_working,
        StatusTone.Waiting => Resource.Color.mark_waiting,
        StatusTone.Attention => Resource.Color.mark_attention,
        _ => Resource.Color.mark_neutral
    };

    private (ThemeMode Theme, StatusIconStyle Icons) Shown
    {
        get
        {
            if (shown is { } known) return known;
            (ThemeMode? Theme, StatusIconStyle? Icons) saved = default;
            try { saved = LaunchAppearance.Read(FolderAccess.DataRoot(context)); }
            catch (InvalidDataException error) { LogFiles.Result(nameof(LaunchAppearance), RunLog.FailureTag(error)); }
            var theme = Old<ThemeMode>();
            var icons = Old<StatusIconStyle>();
            // A saved choice goes before an older one that is still on its way.
            var first = (saved.Theme ?? theme ?? ThemeMode.System, saved.Icons ?? icons ?? KnownBadges);
            shown = first;
            if (theme != null || icons != null) moving = Move(theme, icons);
            return first;
        }
    }

    // The names under which older versions kept the choices.
    private static string Key<T>() where T : struct, Enum => typeof(T) == typeof(ThemeMode) ? "Palette" : "Mark";

    private T? Old<T>() where T : struct, Enum =>
        Enum.TryParse<T>(old.GetString(Key<T>(), null), out var value) && Enum.IsDefined(value) ? value : null;

    // A choice that cannot be saved stays where it is, for the next start of the app.
    private async Task Move(ThemeMode? theme, StatusIconStyle? icons)
    {
        try
        {
            if (await Saved() is not { } saved) return;
            await Take(saved.Theme, theme, Change, Select);
            await Take(saved.StatusIcons, icons, Change, Select);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { LogFiles.Result(nameof(Move), RunLog.FailureTag(error)); }
    }

    private static HostSettings Change<T>(T value) where T : struct => new(Theme: value as ThemeMode?, StatusIcons: value as StatusIconStyle?);

    /// <summary>The settings of the running host; none when it refused to start.</summary>
    internal static async Task<AppSettings?> Saved() => ScreenHost.Value<HostInfo>(
        await new ScreenHost(CancellationToken.None).Call(ScreenHost.Method(CommandKeys.Status), new Empty())).Settings;

    /// <summary>Whether the head of the Files page stands still, once every save under way has ended; it does until the user unpins it. Null while the host has no settings to answer with.</summary>
    internal static Task<bool?> Pinned() => moving.ContinueWith(async _ => await Saved() is { } saved ? saved.PinFilesHeader ?? true : (bool?)null, TaskScheduler.Default).Unwrap();

    /// <summary>Hands the choice an older version kept to the host, unless the host has one, and then lets go of the old one. Returns the choice that holds.
    /// One that cannot be saved holds too and stays where it is, for the next start.</summary>
    internal static async Task<T?> Take<T>(T? saved, T? before, Func<T, HostSettings> change, Action<T> taken) where T : struct
    {
        if (before is not { } kept) return saved;
        try
        {
            if (saved == null) await Send(change(kept));
            taken(saved ?? kept);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { LogFiles.Result(nameof(Take), RunLog.FailureTag(error)); }
        return saved ?? kept;
    }

    /// <summary>Saves a change through the host. Not bound to a screen: once the host has the choice, every screen shows it.</summary>
    internal static Task Send(HostSettings change) =>
        new ScreenHost(CancellationToken.None).Call(ScreenHost.Method(CommandKeys.SettingsTheme), change);

    /// <summary>Saves a change once those before it have ended, saved or refused.</summary>
    internal static Task Save(HostSettings change) => moving = moving.ContinueWith(_ => Send(change), TaskScheduler.Default).Unwrap();

    /// <summary>Saves a choice through the host and then shows it; a choice that cannot be saved changes nothing.</summary>
    internal async Task Save<T>(T value) where T : struct, Enum
    {
        await Save(Change(value));
        Select(value);
    }

    /// <summary>Shows a saved choice and forgets the one an older version kept.</summary>
    internal void Select<T>(T value) where T : struct, Enum
    {
        var before = Shown;
        shown = ((value as ThemeMode?) ?? before.Theme, (value as StatusIconStyle?) ?? before.Icons);
        old.Edit()!.Remove(Key<T>())!.Commit();
        if (shown.Value.Icons != before.Icons) SyncService.IconsChanged();
    }

    internal string Label(ThemeMode value) => ClientText.Get(value.ToString());

    internal void Apply(AppCompatActivity activity)
    {
        var theme = Theme;
        activity.Delegate.SetLocalNightMode(theme switch
        {
            ThemeMode.System => AppCompatDelegate.ModeNightFollowSystem,
            ThemeMode.Light => AppCompatDelegate.ModeNightNo,
            _ => AppCompatDelegate.ModeNightYes
        });
        activity.SetTheme(theme switch
        {
            ThemeMode.Amoled => Resource.Style.ShellAmoled,
            ThemeMode.HighContrast => Resource.Style.ShellContrast,
            _ => Resource.Style.ShellTheme
        });
    }
}
