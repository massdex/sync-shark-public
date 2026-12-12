using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Screens;

namespace SyncShark.Android.Tests;

/// <summary>Checks the visible neighbour before finger-up and the identity of a rebound list row.</summary>
internal static class FoundationTests
{
    internal static bool Neighbours(View frame)
    {
        if (frame is not ViewGroup group || group.GetChildAt(0) is not NavigationPager pager) return false;
        var visible = Enumerable.Range(0,pager.ChildCount).Select(pager.GetChildAt).OfType<ViewGroup>()
            .Where(page => page.ChildCount > 0 && page.GetChildAt(0)!.GetGlobalVisibleRect(new Rect())).ToArray();
        return visible.Length == 2 && pager.ScrollX > 0 && pager.ScrollX < pager.Width;
    }

    internal static void Rows(Main main)
    {
        using var column = new LinearLayout(main);
        int binds = 0;
        var rows = new StableRows<string,(string Id,string Detail)>(column, item => item.Id,
            _ => ListRow.Create(column), (view,item) => { binds++; ListRow.Bind(view,Resource.Drawable.ic_file,item.Id,item.Detail); });
        rows.Update([("a","one"),("b","two")]);
        var first = column.GetChildAt(0)!;
        var trailing = new CheckBox(main) { Checked = true };
        ListRow.Trailing(first).AddView(trailing);
        rows.Update([("b","two"),("a","updated")]);
        Check.Require(binds == 3 && first == column.GetChildAt(1) && trailing.Checked &&
            first.FindViewById<TextView>(Resource.Id.row_detail)!.Text == "updated",nameof(Rows));
    }

    internal static async Task RemovedAnchor(Instrumentation runner,Main main)
    {
        FrameLayout host = null!; ScrollView scroll = null!; LinearLayout column = null!;
        StableRows<int,int> rows = null!;
        const int rowHeight = 80;
        var ids = Enumerable.Range(0,10).ToArray();
        var placed = new TaskCompletionSource(); var restored = new TaskCompletionSource();
        runner.RunOnMainSync(() => {
            host = main.FindViewById<FrameLayout>(global::Android.Resource.Id.Content)!;
            scroll = new ScrollView(main); column = new LinearLayout(main) { Orientation = Orientation.Vertical };
            scroll.AddView(column); host.AddView(scroll,rowHeight,rowHeight * 2);
            rows = new StableRows<int,int>(column,i=>i,_=>new View(main){LayoutParameters=new LinearLayout.LayoutParams(rowHeight,rowHeight)},(_,_)=>{});
            rows.Update(ids);
            AfterLayout(column,placed);
        });
        try {
            await placed.Task.WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            runner.RunOnMainSync(() => {
                scroll.ScrollTo(0,rowHeight * 3 + rowHeight / 2);
                rows.Update(ids.Where(i=>i!=3).ToArray());
                AfterLayout(column,restored);
            });
            await restored.Task.WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            runner.RunOnMainSync(() => Check.Require(column.GetChildAt(3)!.Top - scroll.ScrollY == rowHeight / 2,nameof(RemovedAnchor)));
        } finally { runner.RunOnMainSync(() => host.RemoveView(scroll)); }
    }

    internal static void AfterLayout(View view, TaskCompletionSource done) =>
        AndroidX.Core.View.OneShotPreDrawListener.Add(view,new Java.Lang.Runnable(()=>done.TrySetResult()));
}
