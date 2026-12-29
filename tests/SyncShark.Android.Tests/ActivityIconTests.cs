using Android.Graphics;
using Google.Android.Material.Color;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Checks the painted fin and corner separately, and each recorded file family.</summary>
internal static class ActivityIconTests
{
    internal static void Run(Main main)
    {
        DropboxRow(main);
        using var link=ActivityIcon.Sign(main,GlyphPaths.Link);
        Check.Require(main.Navigation.Menu.FindItem(Resource.Id.tab_pairs)!.Icon is global::Android.Graphics.Drawables.BitmapDrawable pairs &&
            link.Bitmap!.SameAs(pairs.Bitmap),"Pairs navigation uses the Home link");
        ChosenDot(main,link.Bitmap!);
        var toolbar=main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!;
        var original=toolbar.LayoutDirection;
        try {
            foreach(var direction in new[]{global::Android.Views.LayoutDirection.Ltr,global::Android.Views.LayoutDirection.Rtl}) {
                toolbar.LayoutDirection=direction; main.PairsChanged();
                toolbar.Measure(global::Android.Views.View.MeasureSpec.MakeMeasureSpec(toolbar.Width,global::Android.Views.MeasureSpecMode.Exactly),
                    global::Android.Views.View.MeasureSpec.MakeMeasureSpec(toolbar.Height,global::Android.Views.MeasureSpecMode.Exactly));
                toolbar.Layout(toolbar.Left,toolbar.Top,toolbar.Right,toolbar.Bottom);TitleGap(main);
            }
        } finally {toolbar.LayoutDirection=original;main.PairsChanged();}
        var ink=MaterialColors.GetColor(main,Resource.Attribute.colorOnSurface,nameof(Run));
        var tone=main.GetColor(Resource.Color.mark_watching);
        foreach (var style in Enum.GetValues<StatusIconStyle>()) {
            using var mark=ActivityIcon.Mark(main,TrayState.Watching,style);
            var image=mark.Bitmap!;
            int Pixel(int x,int y)=>image.GetPixel(x*image.Width/100,y*image.Height/100);
            Check.Require(Pixel(56,48)==(style==StatusIconStyle.Symbol?ink:tone),style+" fin");
            Check.Require((Color.GetAlphaComponent(Pixel(80,94))!=0)==(style!=StatusIconStyle.Colour),style+" corner");
        }
        (FileGroup Group,string Name)[] cases=[(FileGroup.Documents,"notes.docx"),(FileGroup.Spreadsheets,"cost.csv"),
            (FileGroup.Presentations,"deck.pptx"),(FileGroup.Pdf,"paper.pdf"),(FileGroup.Images,"photo.png"),
            (FileGroup.Video,"film.mp4"),(FileGroup.Audio,"song.mp3"),(FileGroup.Archives,"bundle.zip"),
            (FileGroup.CodeText,"readme.txt"),(FileGroup.CodeText,"readme.TXT"),(FileGroup.Other,"unknown"),(FileGroup.Folders,"folder.pdf")];
        foreach(var (group,name) in cases) {
            var op=group==FileGroup.Folders?Op.CreateLocalFolder:Op.Upload;
            var line=new RunLine(0,null,null,null,new(RunEventKind.Effect,op.ToString(),name,"",""));
            Check.Require(ActivityIcon.ItemPath(line)==GlyphPaths.For(group),name);
        }
        FailedDot(main,new(0,null,null,null,new(RunEventKind.Effect,Op.Upload.ToString(),"notes.docx","","")));
    }
    // The sign of a choice is the plain sign with a dot of the same colour beside its lines.
    private static void ChosenDot(Main main,Bitmap plain)
    {
        using var sign=ActivityIcon.Sign(main,GlyphPaths.Link,chosen:true); var chosen=sign.Bitmap!;
        int x=20*plain.Width/24,y=16*plain.Height/24;
        Check.Require(Color.GetAlphaComponent(plain.GetPixel(x,y))==0 && chosen.GetPixel(x,y)==MaterialColors.GetColor(main,Resource.Attribute.colorOnSurface,nameof(ChosenDot)),nameof(ChosenDot));
        Check.Require(Enumerable.Range(0,plain.Height).All(row=>Enumerable.Range(0,plain.Width).All(column=>
            row>=12*plain.Height/24 && column>=16*plain.Width/24 || plain.GetPixel(column,row)==chosen.GetPixel(column,row))),"The dot changes the link");
    }
    private static void FailedDot(Main main,RunLine line)
    {
        using var fine=ActivityIcon.Item(main,line,false); using var failed=ActivityIcon.Item(main,line,true);
        int At(Bitmap image,int x,int y)=>image.GetPixel(x*image.Width/24,y*image.Height/24);
        Check.Require(At(failed.Bitmap!,18,5)==MaterialColors.GetColor(main,Resource.Attribute.colorError,nameof(FailedDot)) &&
            At(fine.Bitmap!,18,5)!=At(failed.Bitmap!,18,5),nameof(FailedDot));
    }
    private static void DropboxRow(Main main)
    {
        var row=ListRow.Create(main.Page);
        using var mark=ActivityIcon.Dropbox();
        ListRow.Bind(row,mark,string.Empty,string.Empty);
        var image=row.FindViewById<global::Android.Widget.ImageView>(Resource.Id.row_icon)!;
        int size=main.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_icon_size);
        image.Layout(0,0,size,size);
        using var bitmap=Bitmap.CreateBitmap(size,size,Bitmap.Config.Argb8888!)!;
        using var canvas=new Canvas(bitmap); image.Draw(canvas);
        var painted=Enumerable.Range(0,size).Where(y=>Enumerable.Range(0,size).Any(x=>Color.GetAlphaComponent(bitmap.GetPixel(x,y))!=0)).ToArray();
        int expected=(int)Math.Round(size*GlyphPaths.DropboxCanvasHeight/GlyphPaths.DropboxCanvasWidth);
        Check.Require(mark.IntrinsicWidth==size && mark.IntrinsicHeight==expected && painted.Length!=0 &&
            Math.Abs(painted.Length-expected)<=2 && Math.Abs(painted.First()-(size-1-painted.Last()))<=1,nameof(DropboxRow));
    }

    private static void TitleGap(Main main)
    {
        var bar=main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!;
        var mark=bar.Logo!; int size=main.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_icon_size);
        int gutter=main.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        Check.Require(mark.IntrinsicWidth==size+gutter && mark.IntrinsicHeight==size,nameof(TitleGap));
        using var pixels=Bitmap.CreateBitmap(mark.IntrinsicWidth,size,Bitmap.Config.Argb8888!)!;
        using var canvas=new Canvas(pixels); mark.SetBounds(0,0,mark.IntrinsicWidth,size);mark.Draw(canvas);
        var children=Enumerable.Range(0,bar.ChildCount).Select(i=>bar.GetChildAt(i)).ToArray();
        var logo=children.OfType<global::Android.Widget.ImageView>().Single(v=>v.Drawable==mark);
        var title=children.OfType<global::Android.Widget.TextView>().Single(v=>v.Text==bar.Title);
        bool rtl=bar.LayoutDirection==global::Android.Views.LayoutDirection.Rtl;
        Check.Require(rtl?title.Right<=logo.Left:logo.Right<=title.Left,nameof(TitleGap));
        bool Ink(int x)=>Enumerable.Range(0,size).Any(y=>Color.GetAlphaComponent(pixels.GetPixel(x,y))!=0);
        Check.Require(Enumerable.Range(rtl?0:size,gutter).All(x=>!Ink(x)) && Enumerable.Range(rtl?gutter:0,size).Any(Ink),nameof(TitleGap));
    }
}
