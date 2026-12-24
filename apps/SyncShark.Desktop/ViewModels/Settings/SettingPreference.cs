using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Keeps the saved value and its command error together on one Settings row.</summary>
public sealed class SettingPreference<T> : ViewModelBase where T : struct
{
    private readonly Func<T> read;
    private readonly AsyncRelayCommand save;

    internal SettingPreference(string key, Func<T> read, Action<T> write) : this(read, value => {
        write(value); global::SyncShark.Cli.Shared.LogFiles.Result(key,ApiResult.Success.Status,detail:value.ToString()!);
        return Task.FromResult<string?>(null);
    }, key) { }

    /// <summary>A save that finishes later shows the new value only once it has finished, or the reason it returns; <paramref name="key"/> names the row in the log.</summary>
    internal SettingPreference(Func<T> read, Func<T, Task<string?>> write, string? key = null)
    {
        this.read = read;
        save = new(async value => { ErrorMessage = await write((T)value!); if (!HasError) OnPropertyChanged(nameof(Value)); }, value => value is T,
            error => ErrorMessage = global::SyncShark.Cli.Shared.LogFiles.Report(key ?? GetType().Name, error));
    }

    // An explicit old choice needs saving even when it equals the default.
    internal void Import(T value) => save.Execute(value);

    /// <summary>Shows the value read again, after its source changed elsewhere.</summary>
    internal void Reload() => OnPropertyChanged(nameof(Value));

    /// <summary>Reads back the persisted choice, including after an unsuccessful edit.</summary>
    public T Value
    {
        get { try { return read(); } catch (Exception ex) { ErrorMessage = Report(ex); return default; } }
        set
        {
            if (EqualityComparer<T>.Default.Equals(Value, value) && !HasError) return;
            save.Execute(value);
            OnPropertyChanged();
        }
    }
}
