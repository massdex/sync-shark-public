using System.Runtime.CompilerServices;
using Android.App;
using Android.Content;
using Android.Views;
using Android.Views.Inspectors;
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
    /// <summary>The activity that shows a view, or null. The view has the activity's context, possibly wrapped by AppCompat.</summary>
    internal static Activity? Owner(View? view)
    {
        var context=view?.Context;
        while(context is ContextWrapper wrapper and not Activity)context=wrapper.BaseContext;
        return context as Activity;
    }
    /// <summary>Waits until the main thread rests. It never does while the fin of a read that a test holds is drawn: use <see cref="Rendered"/> there.</summary>
    internal static void Rest(Instrumentation runner,[CallerMemberName] string place="",[CallerLineNumber] int line=0) =>
        StageLimit.Block($"{place}:{line} waits for rest",()=>{ runner.WaitForIdleSync(); return true; });
    /// <summary>Opens a screen from outside the app and returns once Android has built it, maybe before it is drawn. While the same screen lives as the first of its task, Android only brings that task forward: then open the second one from the living screen, with the other form.</summary>
    internal static T Start<T>(Instrumentation runner,Intent intent,[CallerMemberName] string place="",[CallerLineNumber] int line=0) where T:Activity =>
        Start<T>(runner,()=>runner.TargetContext!.StartActivity(intent),place,line);
    /// <summary>Opens a screen the way the caller says and returns once Android has built it. The limit also holds while the main thread does not take the call.</summary>
    internal static T Start<T>(Instrumentation runner,Action open,[CallerMemberName] string place="",[CallerLineNumber] int line=0) where T:Activity =>
        StageLimit.Block($"{place}:{line} starts {typeof(T).Name}",()=>Opened<T>(runner,open).GetAwaiter().GetResult());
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
                var limit=Check.HangLimit; var spent=System.Diagnostics.Stopwatch.StartNew();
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
    internal static async Task Rendered(Instrumentation runner,Activity activity,Func<bool> ready,[CallerArgumentExpression(nameof(ready))] string step="")
    {
        Choreographer frames = null!;
        RenderProbe? callback=null;
        try {
            await StageLimit.Run(step,token=>{
                var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // View state can change without a layout callback, and the original decor can detach.
                void Probe(RenderProbe probe) {
                    if (token.IsCancellationRequested) return;
                    // Android asks again by itself in later frames: a failure left to it would end the process, not this wait.
                    try {
                        if (ready()) done.TrySetResult();
                        else frames.PostFrameCallback(probe);
                    } catch (Exception e) { done.TrySetException(e); }
                }
                var first=new RenderProbe(Probe);callback=first;
                runner.RunOnMainSync(()=>{
                    frames = Choreographer.Instance!;
                    Probe(first);
                });
                return done.Task.WaitAsync(token);
            });
        } catch (TimeoutException) {
            // The waited-for screen can be gone and the texts can stand in a sheet, so the log names the screen, the Main that lives, and every window.
            runner.RunOnMainSync(()=>{
                static string Named(Activity? screen)=>screen==null ? "none" : $"{screen} \"{screen.Title}\" destroyed={screen.IsDestroyed} finishing={screen.IsFinishing} focus={screen.HasWindowFocus}";
                global::Android.Util.Log.Info("SyncTests",$"{step}: waited on {Named(activity)}; living Main: {Named(Screens.Main.Shown)}");
                foreach(var window in WindowInspector.GlobalWindowViews)
                    global::Android.Util.Log.Info("SyncTests",step+": "+string.Join(" | ",Tree(window).OfType<TextView>().Where(v=>v.IsShown).Select(v=>v.Text)));
            });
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
