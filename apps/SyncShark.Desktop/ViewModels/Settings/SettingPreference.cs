using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Keeps the saved value and its command error together on one Settings row.</summary>
public sealed class SettingPreference<T> : ViewModelBase where T : struct
{
    private readonly Func<T> read;
    private readonly AsyncRelayCommand save;

    internal SettingPreference(Func<T> read, Action<T> write)
    {
        this.read = read;
        save = Command<T>(value => { write(value); ClearError(); });
    }

    /// <summary>Reads back the persisted choice, including after an unsuccessful edit.</summary>
    public T Value
    {
        get { try { return read(); } catch (Exception ex) { ErrorMessage = ex.Message; return default; } }
        set
        {
            if (EqualityComparer<T>.Default.Equals(Value, value) && !HasError) return;
            save.Execute(value);
            OnPropertyChanged();
        }
    }
}
