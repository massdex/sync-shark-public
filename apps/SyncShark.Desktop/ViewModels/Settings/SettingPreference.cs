using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Keeps the saved value and its command error together on one Settings row.</summary>
public sealed class SettingPreference<T> : ViewModelBase where T : struct
{
    private readonly Func<T> read;
    private readonly AsyncRelayCommand save;
    private readonly Func<T>? applied;

    internal SettingPreference(Func<T> read, Action<T> write, Func<T>? applied = null) : this(read, value => {
        var key = typeof(T) == typeof(bool) ? nameof(SettingsViewModel.StartWithWindows) : typeof(T).Name;
        try { write(value); global::SyncShark.Cli.Shared.LogFiles.Result(key,ApiResult.Success.Status,detail:value.ToString()!); }
        catch (Exception error) { global::SyncShark.Cli.Shared.LogFiles.Result(key,error.GetType().Name); throw; }
        return Task.CompletedTask;
    }) => this.applied = applied;

    /// <summary>A save that finishes later shows the new value only once it has finished.</summary>
    internal SettingPreference(Func<T> read, Func<T, Task> write)
    {
        this.read = read;
        save = Bind(async value => { await write((T)value!); ClearError(); OnPropertyChanged(nameof(Value)); }, value => value is T);
    }

    /// <summary>Shows the value read again, after its source changed elsewhere.</summary>
    internal void Reload() => OnPropertyChanged(nameof(Value));

    /// <summary>Reads back the persisted choice, including after an unsuccessful edit.</summary>
    public T Value
    {
        get { try { return read(); } catch (Exception ex) { ErrorMessage = ex.Message; return applied is null ? default : applied(); } }
        set
        {
            if (EqualityComparer<T>.Default.Equals(Value, value) && !HasError) return;
            save.Execute(value);
            OnPropertyChanged();
        }
    }
}
