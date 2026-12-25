using System;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using AndroidX.Core.Graphics;
using Google.Android.Material.Color;
using SyncShark.Core.Contracts;
using SyncShark.Cli.Shared.Api;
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
            canvas.DrawCircle(BadgeCentre,BadgeCentre,BadgeRadius,paint);
            canvas.Translate(BadgeOrigin,BadgeOrigin); canvas.Scale(BadgeCanvas/GlyphCanvas,BadgeCanvas/GlyphCanvas);
            Stroke(ui,canvas,paint,GlyphPaths.For(state),Resource.Attribute.colorOnSurface);
        });

    /// <summary>One sign of <see cref="GlyphPaths"/>; <paramref name="filled"/> is for a shape that is a surface and not a line.</summary>
    internal static BitmapDrawable Sign(Context ui, string path, int? extent = null, bool filled = false) =>
        Painted(ui,extent ?? Resource.Dimension.shell_icon_size,GlyphCanvas,(canvas,paint)=>{
            if (!filled) { Stroke(ui,canvas,paint,path,Resource.Attribute.colorOnSurface); return; }
            paint.Color = Role(ui,Resource.Attribute.colorOnSurface); Shape(canvas,paint,path);
        });

    /// <summary>The sign of a recorded item, with a red dot when it failed. It has its own colours, so the row shows it without a tint.</summary>
    internal static BitmapDrawable Item(Context ui, RunLine line, bool failed) =>
        Painted(ui,Resource.Dimension.shell_icon_size,GlyphCanvas,(canvas,paint)=>{
            Stroke(ui,canvas,paint,ItemPath(line),Resource.Attribute.colorOnSurfaceVariant);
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
    private static void Stroke(Context ui, Canvas canvas, Paint paint, string geometry, int attribute)
    {
        paint.Color = Role(ui,attribute); paint.SetStyle(Paint.Style.Stroke); paint.StrokeWidth = GlyphStroke;
        paint.StrokeCap = Paint.Cap.Round; paint.StrokeJoin = Paint.Join.Round; Shape(canvas,paint,geometry);
    }
}
