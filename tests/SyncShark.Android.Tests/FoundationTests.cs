using Android.Graphics;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Screens;

namespace SyncShark.Android.Tests;

/// <summary>Checks the visible neighbour before finger-up and the identity of a rebound list row.</summary>
internal static class FoundationTests
{
    internal static void Neighbours(View frame)
    {
        var pager = (NavigationPager)((ViewGroup)frame).GetChildAt(0)!;
        var visible = Enumerable.Range(0,pager.ChildCount).Select(i => (ViewGroup)pager.GetChildAt(i)!)
            .Where(page => page.ChildCount > 0 && page.GetChildAt(0)!.GetGlobalVisibleRect(new Rect())).ToArray();
        Check.Require(visible.Length == 2 && pager.ScrollX > 0 && pager.ScrollX < pager.Width, nameof(Neighbours));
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
}
