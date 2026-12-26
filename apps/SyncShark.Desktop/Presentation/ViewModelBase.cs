namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>Common view-model state: one user-visible error and command helpers that report failures into it.</summary>
public abstract class ViewModelBase : ObservableObject
{
    private string? _errorMessage;

    /// <summary>A readable failure to show in the screen, or null when there is none.</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        protected internal set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    /// <summary>Whether an error message is shown.</summary>
    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>Creates an asynchronous command that reports failures through <see cref="ErrorMessage"/>.</summary>
    protected AsyncRelayCommand Command(Func<Task> execute, Func<bool>? canExecute = null)
    {
        return Bind(_ => execute(), _ => canExecute?.Invoke() ?? true);
    }

    /// <summary>Synchronous actions use the same execution and error boundary.</summary>
    protected AsyncRelayCommand Command(Action action, Func<bool>? allowed = null) =>
        Command(() => { action(); return Task.CompletedTask; }, allowed);

    /// <summary>Pass a selection, including deselection, through the command boundary.</summary>
    protected AsyncRelayCommand Command(Action<object?> action) =>
        Bind(value => { action(value); return Task.CompletedTask; }, _ => true);

    /// <summary>Dispatch a row action only for a matching parameter.</summary>
    protected AsyncRelayCommand Command<T>(Action<T> action, Func<bool>? allowed = null) =>
        Bind(value => { action((T)value!); return Task.CompletedTask; }, value => value is T && (allowed?.Invoke() ?? true));

    /// <summary>A command that stays available while it runs, for an action whose newer run replaces the older one.</summary>
    protected AsyncRelayCommand Restarting(Func<Task> execute) => new(_ => execute(), null, Fail, restarts: true);

    protected internal AsyncRelayCommand Bind(Func<object?, Task> execute, Func<object?, bool> allowed) =>
        new(execute, allowed, Fail);

    private void Fail(Exception error) => ErrorMessage = Report(error);

    /// <summary>Writes the exception text to the log and returns our wording for the screen.</summary>
    protected internal string Report(Exception error) => global::SyncShark.Cli.Shared.LogFiles.Report(GetType().Name, error);

    /// <summary>Clears the last error before a new attempt.</summary>
    protected void ClearError()
    {
        ErrorMessage = null;
    }
}
