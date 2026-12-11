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
    internal static string ItemPath(RunLine line) => RunLineText.Icon(line) switch {
        "folder" => GlyphPaths.For(FileGroup.Folders),
        "file" => GlyphPaths.For(FileTypes.FromExtension(System.IO.Path.GetExtension(line.Event.Path))),
        _ => GlyphPaths.For(TrayState.Off) // the shared info glyph
    };

    internal static BitmapDrawable Draw(Context ui, TrayState? state, Appearance.Mark style, string itemPath = null)
    {
        const int glyphSize = 24;
        var size = ui.Resources.GetDimensionPixelSize(Resource.Dimension.activity_icon_size);
        var bitmap = Bitmap.CreateBitmap(ui.Resources.DisplayMetrics,size,size,Bitmap.Config.Argb8888);
        using var canvas = new Canvas(bitmap);
        using var paint = new Paint(PaintFlags.AntiAlias);
        var ink = new Color(MaterialColors.GetColor(ui,Resource.Attribute.colorOnSurface,nameof(ActivityIcon)));
        if (state is {} mark) {
            canvas.Scale(size/100f,size/100f);
            paint.Color = style == Appearance.Mark.Symbol ? ink : new Color(ui.GetColor(PairStateMapper.Tone(mark) switch {
                StatusTone.Good => Resource.Color.mark_watching, StatusTone.Working => Resource.Color.mark_working,
                StatusTone.Waiting => Resource.Color.mark_waiting, StatusTone.Attention => Resource.Color.mark_attention,
                _ => Resource.Color.mark_neutral }));
            Path(BrandMark.FinPath);
            paint.Color = new Color(ui.GetColor(Resource.Color.mark_wave)); Path(BrandMark.WavePath);
            if (style != Appearance.Mark.Colour) {
                paint.Color = new Color(MaterialColors.GetColor(ui,Resource.Attribute.colorSurface,nameof(ActivityIcon)));
                canvas.DrawCircle(80,80,18,paint);
                canvas.Translate(66,66); canvas.Scale(28f/glyphSize,28f/glyphSize);
                Glyph(GlyphPaths.For(mark));
            }
        } else { canvas.Scale((float)size/glyphSize,(float)size/glyphSize); Glyph(itemPath); }
        return new BitmapDrawable(ui.Resources,bitmap);

        void Path(string geometry) { using var path=PathParser.CreatePathFromPathData(geometry); canvas.DrawPath(path,paint); }
        void Glyph(string geometry) {
            paint.Color=ink; paint.SetStyle(Paint.Style.Stroke); paint.StrokeWidth=1.8f;
            paint.StrokeCap=Paint.Cap.Round; paint.StrokeJoin=Paint.Join.Round; Path(geometry);
        }
    }
}
