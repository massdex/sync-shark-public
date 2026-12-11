namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Marshals host signals onto the UI thread; tests use a synchronous implementation.</summary>
public interface IUiDispatcher
{
    /// <summary>Runs the action on the UI thread, immediately when already there.</summary>
    void Invoke(Action action);
}
