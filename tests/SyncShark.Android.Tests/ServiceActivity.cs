using Android.App;
using Android.OS;
using Android.Runtime;

namespace SyncShark.Android.Tests;

/// <summary>Supplies a window for the picker and setup and an independently observable close.</summary>
[Activity(Exported = false, Theme = "@style/ShellTheme")]
public sealed class ServiceActivity : Activity
{
    /// <inheritdoc/>
    public ServiceActivity() { }
    /// <inheritdoc/>
    public ServiceActivity(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TestStorage? setup;
    internal Task Closed => closed.Task;
    internal static ServiceActivity Launch(Instrumentation runner, Context context)
    {
        using var launch = new Intent(context, typeof(ServiceActivity)).AddFlags(ActivityFlags.NewTask)!;
        return (ServiceActivity)runner.StartActivitySync(launch)!;
    }
    /// <inheritdoc/>
    public override Java.IO.File? NoBackupFilesDir => setup == null ? base.NoBackupFilesDir : new(setup.State);
    /// <inheritdoc/>
    protected override void OnCreate(Bundle? state) { base.OnCreate(state); setup = new TestStorage(ApplicationContext!); }
    /// <inheritdoc/>
    protected override void OnDestroy() { setup?.Dispose(); setup = null; base.OnDestroy(); closed.TrySetResult(); }
}
