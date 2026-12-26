using Android.Text;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Draws a path in one line with a middle ellipsis that keeps both ends visible.</summary>
internal static class PathLabel
{
    // TextUtils shortens the middle contiguously for the measured width; the TextView's own
    // middle ellipsis keeps the dropped span's width, leaving a gap and clipping the tail.
    internal static void Show(TextView view, string path)
    {
        view.Tag = new Java.Lang.String(path);
        view.SetSingleLine(true);
        view.Ellipsize = null;
        view.LayoutChange -= OnLayoutChange;
        view.LayoutChange += OnLayoutChange;
        Apply(view);
    }

    private static void OnLayoutChange(object? sender, View.LayoutChangeEventArgs e) => Apply((TextView)sender!);

    private static void Apply(TextView view)
    {
        var path = view.Tag?.ToString();
        var paint = view.Paint;
        if (string.IsNullOrEmpty(path) || paint == null) return;
        float width = view.Width - view.CompoundPaddingLeft - view.CompoundPaddingRight;
        if (width <= 0) return;
        var text = TextUtils.Ellipsize(path, paint, width, TextUtils.TruncateAt.Middle) ?? path;
        if (text != view.Text) view.Text = text;
    }
}
