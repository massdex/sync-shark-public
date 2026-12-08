using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>Minimal change notification for view models, with no framework dependency.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <inheritdoc />
    /// <summary>Notifies bindings that an observable property has changed.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Sets a field and raises a change when the value differs.</summary>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <summary>Raises a change notification for one property.</summary>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
