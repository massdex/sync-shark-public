using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using AndroidX.Core.Graphics;
using Google.Android.Material.Color;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Paints the shared Windows paths at the phone's display density.</summary>
internal static class ActivityIcon
{
    // Badge geometry from the approved Android design M1 (product-v4-0109), matching the
    // Windows template StatusMark.xaml:6 and CommandGlyph.cs:123-125.
    private const float BrandCanvas = 100f;
    private const float BadgeCentre = 80f;
    private const float BadgeRadius = 18f;
    private const float BadgeOrigin = 66f;
    private const float BadgeCanvas = 28f;
    private const int GlyphCanvas = 24;
    private const float GlyphStroke = 1.8f;

    internal static ShapeDrawable Dropbox()
    {
        var resources = global::Android.App.Application.Context.Resources;
        int width = resources.GetDimensionPixelSize(Resource.Dimension.shell_icon_size);
        var drawable = new ShapeDrawable(new global::Android.Graphics.Drawables.Shapes.PathShape(
            PathParser.CreatePathFromPathData(GlyphPaths.Dropbox),(float)GlyphPaths.DropboxCanvasWidth,(float)GlyphPaths.DropboxCanvasHeight));
        drawable.SetIntrinsicWidth(width);
        drawable.SetIntrinsicHeight((int)System.Math.Round(width * GlyphPaths.DropboxCanvasHeight / GlyphPaths.DropboxCanvasWidth));
        return drawable;
    }

    internal static string ItemPath(RunLine line) => RunLineText.Icon(line) switch {
        "folder" => GlyphPaths.For(FileGroup.Folders),
        "file" => GlyphPaths.For(FileGlyph(System.IO.Path.GetExtension(line.Event.Path))),
        _ => GlyphPaths.For(TrayState.Off) // the shared info glyph
    };

    private static FileGroup FileGlyph(string extension) => extension.ToLowerInvariant() switch {
        ".txt" or ".md" or ".log" or ".json" or ".xml" or ".yaml" or ".yml" or ".toml" or ".ini" => FileGroup.Documents,
        _ => FileTypes.FromExtension(extension)
    };

    internal static BitmapDrawable Draw(Context ui, TrayState? state, Appearance.Mark style, string itemPath = null, int? extent = null)
    {
        var size = ui.Resources.GetDimensionPixelSize(extent ?? Resource.Dimension.activity_icon_size);
        var bitmap = Bitmap.CreateBitmap(ui.Resources.DisplayMetrics,size,size,Bitmap.Config.Argb8888);
        using var canvas = new Canvas(bitmap);
        using var paint = new Paint(PaintFlags.AntiAlias);
        var ink = new Color(MaterialColors.GetColor(ui,Resource.Attribute.colorOnSurface,nameof(ActivityIcon)));
        if (state is {} mark) {
            canvas.Scale(size/BrandCanvas,size/BrandCanvas);
            paint.Color = style == Appearance.Mark.Symbol ? ink : new Color(ui.GetColor(Appearance.StatusColour(mark)));
            Path(BrandMark.FinPath);
            paint.Color = new Color(ui.GetColor(Resource.Color.mark_wave)); Path(BrandMark.WavePath);
            if (style != Appearance.Mark.Colour) {
                paint.Color = new Color(MaterialColors.GetColor(ui,Resource.Attribute.colorSurface,nameof(ActivityIcon)));
                canvas.DrawCircle(BadgeCentre,BadgeCentre,BadgeRadius,paint);
                canvas.Translate(BadgeOrigin,BadgeOrigin); canvas.Scale(BadgeCanvas/GlyphCanvas,BadgeCanvas/GlyphCanvas);
                Glyph(GlyphPaths.For(mark));
            }
        } else { canvas.Scale((float)size/GlyphCanvas,(float)size/GlyphCanvas); Glyph(itemPath); }
        return new BitmapDrawable(ui.Resources,bitmap);

        void Path(string geometry) { using var path=PathParser.CreatePathFromPathData(geometry); canvas.DrawPath(path,paint); }
        void Glyph(string geometry) {
            paint.Color=ink; paint.SetStyle(Paint.Style.Stroke); paint.StrokeWidth=GlyphStroke;
            paint.StrokeCap=Paint.Cap.Round; paint.StrokeJoin=Paint.Join.Round; Path(geometry);
        }
    }
}
