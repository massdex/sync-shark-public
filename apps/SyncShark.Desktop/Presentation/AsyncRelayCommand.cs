using System.Windows.Input;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>An asynchronous command that stays busy until its work finishes and reports failures to its owner.</summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private readonly Action<Exception>? _onError;

    /// <summary>Creates the command from its action, optional guard and error handler.</summary>
    internal AsyncRelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null,
        Action<Exception>? onError = null)
    {
        _execute = execute;
        _canExecute = canExecute;
        _onError = onError;
    }

    /// <inheritdoc />
    /// <summary>Notifies bound controls to reevaluate command availability.</summary>
    public event EventHandler? CanExecuteChanged;

    /// <summary>Whether the command is running now; a second click is refused while true.</summary>
    public bool IsExecuting { get; private set; }

    /// <inheritdoc />
    /// <summary>Evaluates whether the command is available for the supplied parameter.</summary>
    public bool CanExecute(object? parameter)
    {
        try { return !IsExecuting && (_canExecute?.Invoke(parameter) ?? true); }
        catch (Exception ex) { _onError?.Invoke(ex); return false; }
    }

    /// <inheritdoc />
    /// <summary>Invokes the configured action for the supplied command parameter.</summary>
    public async void Execute(object? parameter)
    {
        await ExecuteAsync(parameter).ConfigureAwait(true);
    }

    /// <summary>Runs the command once and completes when its work does; used by tests and by Execute.</summary>
    public async Task ExecuteAsync(object? parameter = null)
    {
        try
        {
            if (!CanExecute(parameter)) return;
            IsExecuting = true;
            try { RaiseCanExecuteChanged(); await _execute(parameter).ConfigureAwait(true); }
            finally { IsExecuting = false; RaiseCanExecuteChanged(); }
        }
        catch (Exception ex) { _onError?.Invoke(ex); }
    }

    /// <summary>Re-evaluates the guard.</summary>
    public void RaiseCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
