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
    internal static async Task<T> Opened<T>(Instrumentation runner,Action open) where T:Activity
    {
        var monitor=runner.AddMonitor(Java.Lang.Class.FromType(typeof(T)).Name!,null,false)!;
        try {
            runner.RunOnMainSync(open);
            var next=await Task.Run(()=>runner.WaitForMonitorWithTimeout(monitor,(long)TimeSpan.FromSeconds(EngineSettings.QuietSeconds).TotalMilliseconds));
            return next as T ?? throw new InvalidDataException(nameof(Opened)+": "+typeof(T).Name);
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
