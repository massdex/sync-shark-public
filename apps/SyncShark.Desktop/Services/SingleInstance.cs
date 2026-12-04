using System.IO;
using System.Threading;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>
/// One Desktop instance per Windows user (R13), with a signal that raises the open window. The scope is
/// always the per-user Global object: if Windows does not permit it, the start fails rather than
/// silently substituting a session-local scope that another session could bypass.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private Thread? _listener;
    private volatile bool _disposed;

    /// <summary>Creates the per-user mutex and event, or signals the running instance.</summary>
    public SingleInstance()
    {
        if (!TryCreate(InstanceName.ForCurrentUser(), out var mutex, out var activate, out var createdNew))
        {
            throw new InvalidOperationException(DesktopText.Get("InstanceUnavailable"));
        }

        _mutex = mutex;
        _activate = activate;
        IsFirstInstance = createdNew;
        if (!createdNew)
        {
            _activate.Set();
        }
    }

    /// <summary>Raised on a background thread when a second start asks the open window to come forward.</summary>
    public event Action? ActivationRequested;

    /// <summary>Whether this process is the one Desktop instance for the user.</summary>
    public bool IsFirstInstance { get; }

    /// <summary>Starts listening for activation signals; call only on the first instance.</summary>
    public void Listen()
    {
        if (!IsFirstInstance || _listener is not null)
        {
            return;
        }

        _listener = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "Sync Shark Desktop activation",
        };
        _listener.Start();
    }

    /// <summary>Releases the mutex and stops the listener.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_listener != null) _activate.Set();
        _activate.Dispose();
        if (IsFirstInstance)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
    }

    private void ListenLoop()
    {
        while (!_disposed)
        {
            try
            {
                if (_activate.WaitOne())
                {
                    if (!_disposed)
                    {
                        ActivationRequested?.Invoke();
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private static bool TryCreate((string Mutex, string Event) names, out Mutex mutex,
        out EventWaitHandle activate, out bool createdNew)
    {
        mutex = null!;
        activate = null!;
        createdNew = false;
        try
        {
            mutex = new Mutex(true, names.Mutex, out createdNew);
            activate = new EventWaitHandle(false, EventResetMode.AutoReset, names.Event);
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            mutex?.Dispose();
            activate?.Dispose();
            return false;
        }
    }
}
