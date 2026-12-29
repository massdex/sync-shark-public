using System;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using AndroidX.Core.Graphics;
using Google.Android.Material.Color;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Paints the shared Windows paths at the phone's display density.</summary>
internal static class ActivityIcon
{
    // Badge geometry from the Android design, matching the
    // Windows template StatusMark.xaml:6 and CommandGlyph.cs:123-125.
    private const float BrandCanvas = 100f;
    private const float BadgeCentre = 80f;
    private const float BadgeRadius = 18f;
    private const float BadgeOrigin = 66f;
    private const float BadgeCanvas = 28f;
    private const int GlyphCanvas = 24;
    private const float GlyphStroke = 1.8f;
    // On an icon of 24 dp the line of the badge is half a dp thin; at twice the size it is one dp, a whole pixel on every screen.
    private const float SilhouetteBadge = 2f;
    // The point that stays in place while the badge grows, so that its sign ends at the edge of the canvas.
    private const float SilhouettePivot = SilhouetteBadge * (BadgeOrigin + BadgeCanvas) - BrandCanvas;
    // The dot of the approved drawing: 7 wide in a gap of 2 on every side, in the upper corner of the 24 canvas.
    private const float DotRadius = 3.5f;
    private const float DotRing = DotRadius + 2f;

    internal static ShapeDrawable Dropbox()
    {
        var resources = global::Android.App.Application.Context.Resources!;
        int width = resources.GetDimensionPixelSize(Resource.Dimension.shell_icon_size);
        var drawable = new ShapeDrawable(new global::Android.Graphics.Drawables.Shapes.PathShape(
            PathParser.CreatePathFromPathData(GlyphPaths.Dropbox)!,(float)GlyphPaths.DropboxCanvasWidth,(float)GlyphPaths.DropboxCanvasHeight));
        drawable.SetIntrinsicWidth(width);
        drawable.SetIntrinsicHeight((int)System.Math.Round(width * GlyphPaths.DropboxCanvasHeight / GlyphPaths.DropboxCanvasWidth));
        return drawable;
    }

    internal static string ItemPath(RunLine line) => RunLineText.Icon(line) switch {
        "folder" => GlyphPaths.For(FileGroup.Folders),
        "file" => GlyphPaths.For(FileTypes.FromExtension(System.IO.Path.GetExtension(line.Event.Path))),
        _ => GlyphPaths.For(TrayState.Off) // the shared info glyph
    };

    /// <summary>The fin of a state with its corner sign, in the chosen icon style.</summary>
    internal static BitmapDrawable Mark(Context ui, TrayState state, StatusIconStyle style, int? extent = null) =>
        Painted(ui,extent ?? Resource.Dimension.activity_icon_size,BrandCanvas,(canvas,paint)=>{
            paint.Color = style == StatusIconStyle.Symbol ? Role(ui,Resource.Attribute.colorOnSurface) : new Color(ui.GetColor(Appearance.StatusColour(state)));
            Shape(canvas,paint,BrandMark.FinPath);
            paint.Color = new Color(ui.GetColor(Resource.Color.mark_wave)); Shape(canvas,paint,BrandMark.WavePath);
            if (style == StatusIconStyle.Colour) return;
            paint.Color = Role(ui,Resource.Attribute.colorSurface);
            Badge(canvas,paint,state,Role(ui,Resource.Attribute.colorOnSurface));
        });

    /// <summary>The fin of a state for the status bar, where Android keeps only the shape: white, with its sign in a gap and larger than on <see cref="Mark"/>.</summary>
    internal static BitmapDrawable Silhouette(Context ui, TrayState state) =>
        Painted(ui,Resource.Dimension.shell_icon_size,BrandCanvas,(canvas,paint)=>{
            paint.Color = Color.White;
            Shape(canvas,paint,BrandMark.FinPath); Shape(canvas,paint,BrandMark.WavePath);
            canvas.Scale(SilhouetteBadge,SilhouetteBadge,SilhouettePivot,SilhouettePivot);
            using var clear = new PorterDuffXfermode(PorterDuff.Mode.Clear);
            paint.SetXfermode(clear);
            Badge(canvas,paint,state,Color.White);
        });

    /// <summary>One sign of <see cref="GlyphPaths"/>; <paramref name="filled"/> is for a shape that is a surface and not a line, <paramref name="chosen"/> adds the dot of a choice.</summary>
    internal static BitmapDrawable Sign(Context ui, string path, int? extent = null, bool filled = false, bool chosen = false) =>
        Painted(ui,extent ?? Resource.Dimension.shell_icon_size,GlyphCanvas,(canvas,paint)=>{
            paint.Color = Role(ui,Resource.Attribute.colorOnSurface);
            if (chosen) Shape(canvas,paint,ui.GetString(Resource.String.chosen_dot));
            if (filled) Shape(canvas,paint,path); else Stroke(canvas,paint,path,paint.Color);
        });

    /// <summary>The sign of a recorded item, with a red dot when it failed. It has its own colours, so the row shows it without a tint.</summary>
    internal static BitmapDrawable Item(Context ui, RunLine line, bool failed) =>
        Painted(ui,Resource.Dimension.shell_icon_size,GlyphCanvas,(canvas,paint)=>{
            Stroke(canvas,paint,ItemPath(line),Role(ui,Resource.Attribute.colorOnSurfaceVariant));
            if (!failed) return;
            paint.SetStyle(Paint.Style.Fill);
            using (var clear = new PorterDuffXfermode(PorterDuff.Mode.Clear)) {
                paint.SetXfermode(clear); canvas.DrawCircle(GlyphCanvas-DotRing,DotRing,DotRing,paint); paint.SetXfermode(null);
            }
            paint.Color = Role(ui,Resource.Attribute.colorError);
            canvas.DrawCircle(GlyphCanvas-DotRing,DotRing,DotRadius,paint);
        });

    private static BitmapDrawable Painted(Context ui, int extent, float units, Action<Canvas,Paint> draw)
    {
        var resources = ui.Resources!;
        var size = resources.GetDimensionPixelSize(extent);
        var bitmap = Bitmap.CreateBitmap(resources.DisplayMetrics,size,size,Bitmap.Config.Argb8888!);
        using var canvas = new Canvas(bitmap);
        using var paint = new Paint(PaintFlags.AntiAlias);
        canvas.Scale(size/units,size/units);
        draw(canvas,paint);
        return new BitmapDrawable(resources,bitmap);
    }
    private static Color Role(Context ui, int attribute) => new(MaterialColors.GetColor(ui,attribute,nameof(ActivityIcon)));
    private static void Shape(Canvas canvas, Paint paint, string geometry) { using var path = PathParser.CreatePathFromPathData(geometry)!; canvas.DrawPath(path,paint); }
    // The caller's paint makes the ground of the sign: a colour, or a gap.
    private static void Badge(Canvas canvas, Paint paint, TrayState state, Color ink)
    {
        canvas.DrawCircle(BadgeCentre,BadgeCentre,BadgeRadius,paint);
        paint.SetXfermode(null);
        canvas.Translate(BadgeOrigin,BadgeOrigin); canvas.Scale(BadgeCanvas/GlyphCanvas,BadgeCanvas/GlyphCanvas);
        Stroke(canvas,paint,GlyphPaths.For(state),ink);
    }
    private static void Stroke(Canvas canvas, Paint paint, string geometry, Color ink)
    {
        paint.Color = ink; paint.SetStyle(Paint.Style.Stroke); paint.StrokeWidth = GlyphStroke;
        paint.StrokeCap = Paint.Cap.Round; paint.StrokeJoin = Paint.Join.Round; Shape(canvas,paint,geometry);
    }
}
