using Android.Graphics;
using Google.Android.Material.Color;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Checks the painted fin and corner separately, and each recorded file family.</summary>
internal static class ActivityIconTests
{
    internal static void Run(Main main)
    {
        var ink=MaterialColors.GetColor(main,Resource.Attribute.colorOnSurface,nameof(Run));
        var tone=main.GetColor(Resource.Color.mark_watching);
        foreach (var style in Enum.GetValues<Appearance.Mark>()) {
            using var mark=ActivityIcon.Draw(main,TrayState.Watching,style);
            var image=mark.Bitmap!;
            int Pixel(int x,int y)=>image.GetPixel(x*image.Width/100,y*image.Height/100);
            Check.Require(Pixel(56,48)==(style==Appearance.Mark.Symbol?ink:tone),style+" fin");
            Check.Require((Color.GetAlphaComponent(Pixel(80,94))!=0)==(style!=Appearance.Mark.Colour),style+" corner");
        }
        (FileGroup Group,string Name)[] cases=[(FileGroup.Documents,"notes.docx"),(FileGroup.Spreadsheets,"cost.csv"),
            (FileGroup.Presentations,"deck.pptx"),(FileGroup.Pdf,"paper.pdf"),(FileGroup.Images,"photo.png"),
            (FileGroup.Video,"film.mp4"),(FileGroup.Audio,"song.mp3"),(FileGroup.Archives,"bundle.zip"),
            (FileGroup.CodeText,"readme.txt"),(FileGroup.Other,"unknown"),(FileGroup.Folders,"folder.pdf")];
        foreach(var (group,name) in cases) {
            var op=group==FileGroup.Folders?Op.CreateLocalFolder:Op.Upload;
            var line=new RunLine(0,null,null,null,new(RunEventKind.Effect,op.ToString(),name,"",""));
            Check.Require(ActivityIcon.ItemPath(line)==GlyphPaths.For(group),name);
        }
    }
}
