using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>One list-row layout with a caller-owned trailing slot for metadata or an action.</summary>
internal static class ListRow
{
    internal static View Create(ViewGroup parent) => LayoutInflater.From(parent.Context).Inflate(Resource.Layout.list_row,parent,false);

    internal static void Bind(View row, int icon, string title, string detail) =>
        Bind(row,icon==0?null:row.Context.GetDrawable(icon),title,detail);

    internal static void Bind(View row, global::Android.Graphics.Drawables.Drawable icon, string title, string detail)
    {
        row.ContentDescription = string.IsNullOrEmpty(detail) ? title : title + row.Context.GetString(Resource.String.row_separator) + detail;
        row.FindViewById<ImageView>(Resource.Id.row_icon).SetImageDrawable(icon);
        row.FindViewById<TextView>(Resource.Id.row_title).Text = title;
        row.FindViewById<TextView>(Resource.Id.row_detail).Text = detail;
    }

    internal static FrameLayout Trailing(View row) => row.FindViewById<FrameLayout>(Resource.Id.row_trailing);
}
