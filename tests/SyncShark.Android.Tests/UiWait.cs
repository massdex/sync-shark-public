using Android.App;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Tests;

/// <summary>Shared instrumentation waits and view-tree inspection for the visible Android UI.</summary>
internal static class UiWait
{
    internal static IEnumerable<View> Tree(View view)
    {
        yield return view;
        if(view is ViewGroup group)for(int i=0;i<group.ChildCount;i++)foreach(var child in Tree(group.GetChildAt(i)!))yield return child;
    }
    internal static Task<T> Opened<T>(Instrumentation runner,Action open) where T:Activity =>
        Opened<T>(runner,openAsync:()=>{
            runner.RunOnMainSync(open);
            return Task.CompletedTask;
        });

    internal static async Task<T> Opened<T>(Instrumentation runner,Func<Task> openAsync) where T:Activity
    {
        var monitor=runner.AddMonitor(Java.Lang.Class.FromType(typeof(T)).Name!,null,false)!;
        try {
            await openAsync();
            return await Task.Run(()=>{
                // Java's Object.wait may return early without a notify (spurious wake-up), and the monitor
                // reports that as null, the same as a timeout; only the spent budget means "not opened".
                var limit=TimeSpan.FromSeconds(EngineSettings.QuietSeconds); var spent=System.Diagnostics.Stopwatch.StartNew();
                while(true) {
                    var remaining=limit-spent.Elapsed;
                    if(remaining<=TimeSpan.Zero) break;
                    if(monitor.WaitForActivityWithTimeout((long)Math.Ceiling(remaining.TotalMilliseconds)) is T next) return next;
                    global::Android.Util.Log.Info("SyncTests",$"{nameof(Opened)}: {typeof(T).Name} wait returned empty after {spent.ElapsedMilliseconds} ms; starts seen={monitor.Hits}");
                }
                throw new InvalidDataException(nameof(Opened)+": "+typeof(T).Name+"; starts seen="+monitor.Hits);
            });
        } finally { runner.RemoveMonitor(monitor); }
    }
    internal static async Task Rendered(Instrumentation runner,Activity activity,Func<bool> ready,[System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ready))] string step="")
    {
        var root=activity.Window!.DecorView;
        Choreographer frames = null!;
        RenderProbe? callback=null;
        try {
            await StageLimit.Run(step,token=>{
                var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // View state can change without a layout callback, and the original decor can detach.
                void Probe(RenderProbe probe) {
                    if (token.IsCancellationRequested) return;
                    if (ready()) done.TrySetResult();
                    else frames.PostFrameCallback(probe);
                }
                var first=new RenderProbe(Probe);callback=first;
                runner.RunOnMainSync(()=>{
                    frames = Choreographer.Instance!;
                    Probe(first);
                });
                return done.Task.WaitAsync(token);
            });
        } catch (TimeoutException) {
            runner.RunOnMainSync(()=>global::Android.Util.Log.Info("SyncTests",step+": "+string.Join(" | ",Tree(root).OfType<TextView>().Where(v=>v.IsShown).Select(v=>v.Text))));
            throw;
        } finally {
            if (callback is {} posted) { runner.RunOnMainSync(()=>frames.RemoveFrameCallback(posted)); posted.Dispose(); }
        }
    }
    private sealed class RenderProbe(Action<RenderProbe> probe) : Java.Lang.Object, Choreographer.IFrameCallback
    {
        public void DoFrame(long frameTimeNanos) => probe(this);
    }
}
