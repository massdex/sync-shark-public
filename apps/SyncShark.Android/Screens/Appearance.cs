using System;
using Android.Content;
using AndroidX.AppCompat.App;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The phone's appearance choices and their mapping to native themes.</summary>
internal sealed class Appearance(Context context)
{
    internal enum Palette { System, Light, Dark, Amoled, HighContrast }
    internal enum Mark { Colour, Symbol, Combined }
    private readonly ISharedPreferences preferences = context.GetSharedPreferences(nameof(Appearance), FileCreationMode.Private);
    internal Palette Theme => Read(Palette.System);
    internal Mark Badges => Read(Mark.Combined);

    internal static int StatusColour(TrayState state) => PairStateMapper.Tone(state) switch {
        StatusTone.Good => Resource.Color.mark_watching, StatusTone.Working => Resource.Color.mark_working,
        StatusTone.Waiting => Resource.Color.mark_waiting, StatusTone.Attention => Resource.Color.mark_attention,
        _ => Resource.Color.mark_neutral
    };

    private T Read<T>(T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(preferences.GetString(typeof(T).Name, null), out var value) && Enum.IsDefined(value) ? value : fallback;

    internal void Select<T>(T value) where T : struct, Enum => preferences.Edit().PutString(typeof(T).Name, value.ToString()).Apply();
    internal string Label(Palette value) => context.GetString(value switch {
        Palette.Dark => Resource.String.theme_dark, Palette.Light => Resource.String.theme_light,
        Palette.Amoled => Resource.String.theme_amoled, Palette.HighContrast => Resource.String.theme_high_contrast,
        _ => Resource.String.theme_system
    });

    internal void Apply(AppCompatActivity activity)
    {
        var theme = Theme;
        activity.Delegate.SetLocalNightMode(theme switch {
            Palette.System => AppCompatDelegate.ModeNightFollowSystem, Palette.Light => AppCompatDelegate.ModeNightNo,
            _ => AppCompatDelegate.ModeNightYes
        });
        activity.SetTheme(theme switch {
            Palette.Amoled => Resource.Style.ShellAmoled, Palette.HighContrast => Resource.Style.ShellContrast,
            _ => Resource.Style.ShellTheme
        });
    }
}
