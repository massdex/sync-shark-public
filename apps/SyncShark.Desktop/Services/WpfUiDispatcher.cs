using System.Windows;
using System.Windows.Threading;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Dispatches onto the WPF application's UI thread.</summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher? _dispatcher;

    /// <summary>Creates the dispatcher for the current application.</summary>
    public WpfUiDispatcher()
    {
        _dispatcher = Application.Current?.Dispatcher;
    }

    /// <inheritdoc />
    /// <summary>Runs the supplied action through this dispatcher's execution context.</summary>
    public void Invoke(Action action)
    {
        Invoke(_dispatcher, action);
    }

    internal static void Invoke(Dispatcher? dispatcher, Action action)
    {
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }
}
