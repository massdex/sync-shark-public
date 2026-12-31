using System.Linq;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>One list-row layout with a caller-owned trailing slot for an action.</summary>
internal static class ListRow
{
    // From this text size on the approved drawings put the time and the size on the last line.
    internal const float LargeText = 1.3f;

    internal static View Create(ViewGroup parent) => LayoutInflater.From(parent.Context)!.Inflate(Resource.Layout.list_row,parent,false)!;

    internal static void Bind(View row, int icon, string title, string? detail) =>
        Bind(row,icon==0?null:row.Context!.GetDrawable(icon),title,detail);

    internal static void Bind(View row, global::Android.Graphics.Drawables.Drawable? icon, string title, string? detail)
    {
        row.FindViewById<ImageView>(Resource.Id.row_icon)!.SetImageDrawable(icon);
        row.FindViewById<TextView>(Resource.Id.row_title)!.Text = title;
        row.FindViewById<TextView>(Resource.Id.row_detail)!.Text = detail;
        row.ContentDescription = Joined(row,title,detail);
    }

    /// <summary>The pair line, and the time and the size beside the text; a time without a size stands in the middle. The state sign brings its own colour. Call it after <c>Bind</c>.</summary>
    internal static void Facts(View row, string? pair, string? time, string? size, global::Android.Graphics.Drawables.Drawable? state = null)
    {
        row.ContentDescription = Joined(row,row.FindViewById<TextView>(Resource.Id.row_title)!.Text,row.FindViewById<TextView>(Resource.Id.row_detail)!.Text,pair,time,size);
        var facts = row.FindViewById(Resource.Id.row_facts)!;
        if (row.Resources!.Configuration!.FontScale >= LargeText) {
            (time,size) = (Joined(row,time,size),null);
            var last = row.FindViewById<LinearLayout>(Resource.Id.row_last)!;
            if (facts.Parent != last) { ((ViewGroup)facts.Parent!).RemoveView(facts); last.AddView(facts); }
        }
        Show(row,Resource.Id.row_pair,pair);
        Show(row,Resource.Id.row_time,time);
        Show(row,Resource.Id.row_size,size);
        bool middle = string.IsNullOrEmpty(size);
        var place = (LinearLayout.LayoutParams)facts.LayoutParameters!;
        place.Gravity = middle ? GravityFlags.CenterVertical : GravityFlags.Top;
        // The text beside it keeps this distance from the top.
        facts.SetPadding(0,middle ? 0 : row.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap),0,0);
        facts.LayoutParameters = place;
        var mark = row.FindViewById<ImageView>(Resource.Id.row_state)!;
        mark.SetImageDrawable(state);
        mark.Visibility = state == null ? ViewStates.Gone : ViewStates.Visible;
    }

    /// <summary>The small bar below the text; null hides it.</summary>
    internal static void Progress(View row, double? fraction)
    {
        var bar = row.FindViewById<ProgressBar>(Resource.Id.row_progress)!;
        bar.Visibility = fraction == null ? ViewStates.Gone : ViewStates.Visible;
        bar.Progress = (int)((fraction ?? 0)*bar.Max);
    }

    internal static FrameLayout Trailing(View row) => row.FindViewById<FrameLayout>(Resource.Id.row_trailing)!;

    private static string Joined(View row, params string?[] parts) =>
        string.Join(row.Context!.GetString(Resource.String.row_separator),parts.Where(part => !string.IsNullOrEmpty(part)));
    private static void Show(View row, int id, string? text)
    {
        var view = row.FindViewById<TextView>(id)!;
        view.Text = text;
        view.Visibility = string.IsNullOrEmpty(text) ? ViewStates.Gone : ViewStates.Visible;
    }
}
