using System.Text.Json;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Graphics.Pdf;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Path = System.IO.Path;
using Screen = SyncShark.Android.Tests.FilesPageTests.Screen;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Tests;

/// <summary>The preview sheet over a stand-in for the host: the page it draws, the reasons it gives, what closing it stops, and what the log says.</summary>
internal static class FilePreviewTests
{
    internal static readonly Func<Screen,Task>[] Cases=[FirstPage,TallPage,Closing,Turning,Refusal,Again,BrokenPdf,DeadVideo];
    private const string Account="account-one",Leaf="Private plan.pdf",Location="Folder/"+Leaf,Dead="127.0.0.1:9";
    private static readonly string Started=LogLine.InProgressOutcome+"|";

    /// <summary>Opens the sheet; the answer sends its bytes from a worker thread, as the host does.</summary>
    private static void Show(Screen s,ScreenActivity at,Func<Func<byte[],Task>,CancellationToken,Task<ApiResult>> answer)=>s.Do(()=>FilePreviewSheet.Show(at,(method,input,token,output)=>{
        Check.Require(method==ScreenHost.Method(nameof(ItemPreview)) && input is ItemPreview { Account:Account,Path:Location } && token.CanBeCanceled,"Unexpected request "+method);
        return answer(bytes=>Task.Run(()=>output!(JsonSerializer.SerializeToElement(new PreviewChunk(bytes),JsonSerializerOptions.Web))),token);
    },Account,new Target(new FolderChild(Leaf,false,1),"Folder",Location)));
    private static Func<Func<byte[],Task>,CancellationToken,Task<ApiResult>> Pdf(byte[] file)=>async(send,_)=>{
        await send(file[..(file.Length/2)]); await send(file[(file.Length/2)..]); return new(ApiResult.Ok,new PreviewResult(PreviewResult.Pdf)); };
    /// <summary>A document whose pages have one size and one colour each.</summary>
    private static byte[] Document(int width,int height,params Color[] pages)
    {
        var document=new PdfDocument();
        try {
            for(int i=0;i<pages.Length;i++) {
                var page=document.StartPage(new PdfDocument.PageInfo.Builder(width,height,i+1).Create())!; page.Canvas!.DrawColor(pages[i]); document.FinishPage(page);
            }
            using var file=new MemoryStream(); document.WriteTo(file); return file.ToArray();
        } finally { document.Close(); }
    }
    private static Task Says(Screen s,string text)=>s.Until(()=>Screen.Sheet<TextView>(Resource.Id.preview_line)?.Text==text,text);
    private static async Task Close(Screen s) { s.Do(()=>Check.Require(Screen.Sheet<ImageButton>(Resource.Id.sheet_close).PerformClick(),"close")); await s.Until(()=>s.Main.HasWindowFocus,"sheet closed"); }
    /// <summary>The files a preview has added to the cache since the call and not deleted.</summary>
    private static Func<int> Cached(Screen s)
    {
        string[] Files()=>[..Directory.EnumerateFiles(s.Main.CacheDir!.AbsolutePath).Where(f=>Guid.TryParseExact(Path.GetFileName(f),"N",out _))];
        var before=Files(); return ()=>Files().Except(before).Count();
    }
    /// <summary>What the log has gained must be exactly these lines, and no log may hold the file's name or address.</summary>
    private static void Logged(Func<string[]> results,params string[] expected)
    {
        var lines=results(); Check.Require(lines.SequenceEqual(expected),"Log: "+string.Join(" / ",lines));
        foreach(var path in Directory.EnumerateFiles(ResourceNames.LogDirectory(FolderAccess.DataRoot(global::Android.App.Application.Context)),ResourceNames.LogPattern)) {
            using var file=new StreamReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)); var text=file.ReadToEnd();
            Check.Require(!text.Contains(Leaf) && !text.Contains(Dead),"The log names the file or its address");
        }
    }
    private static Bitmap Drawn()=>((BitmapDrawable)Screen.Sheet<ImageView>(Resource.Id.preview_page).Drawable!).Bitmap!;

    /// <summary>Notices another page than the first, a wrong count, a stream drawn from its end, a file that stays, and a missing log line.</summary>
    private static async Task FirstPage(Screen s)
    {
        var results=UpdateCheckTests.Results(nameof(ItemPreview)); var cached=Cached(s);
        Show(s,s.Main,Pdf(Document(200,100,Color.Red,Color.Blue))); await Says(s,ClientText.Format(ClientKey.FilesPageCount,2));
        s.Do(()=>{ var page=Drawn(); Check.Require(page.GetPixel(page.Width/2,page.Height/2)==Color.Red.ToArgb() && Math.Abs(page.Width-2*page.Height)<=2,"Not the first page in its shape"); });
        Check.Require(cached()==0,"The drawn file was left behind"); Logged(results,Started,ApiResult.Ok+"|"); await Close(s);
    }

    /// <summary>Notices a page that is drawn at the width of the screen, whatever its height: this one would take hundreds of megabytes.</summary>
    private static async Task TallPage(Screen s)
    {
        Show(s,s.Main,Pdf(Document(100,14000,Color.Red))); await Says(s,ClientText.Format(ClientKey.FilesPageCount,1));
        s.Do(()=>{ var page=Drawn(); var screen=s.Main.Resources!.DisplayMetrics!; Check.Require(page.Width<=screen.WidthPixels && page.Height<=screen.HeightPixels && page.Height>=screen.HeightPixels-1,"The page is drawn at "+page.Width+" x "+page.Height); });
        await Close(s);
    }

    /// <summary>Sends some bytes and then waits until the read is cancelled.</summary>
    private static (Func<Func<byte[],Task>,CancellationToken,Task<ApiResult>> Answer,Task<CancellationToken> Began) Unfinished()
    {
        var began=new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        return (async(send,token)=>{ await send([1,2,3]); began.SetResult(token); await Task.Delay(Timeout.Infinite,token); return new(ApiResult.Ok); },began.Task);
    }

    /// <summary>Notices a read that goes on after the sheet is closed, a file that stays, and a close that the log takes for a failure.</summary>
    private static async Task Closing(Screen s)
    {
        var results=UpdateCheckTests.Results(nameof(ItemPreview)); var cached=Cached(s); var (answer,began)=Unfinished();
        Show(s,s.Main,answer); var read=await StageLimit.Run("first bytes",token=>began.WaitAsync(token)); Check.Require(cached()==1 && !read.IsCancellationRequested,"The bytes are not in one cache file");
        await Close(s); await s.Until(()=>read.IsCancellationRequested && cached()==0 && results().Length==2,"the read stopped and its file is gone"); Logged(results,Started,LogLine.Stopped+"|");
    }

    /// <summary>Notices a preview that outlives its activity: a read that goes on, a file that stays, or a sheet over the new activity.</summary>
    private static async Task Turning(Screen s)
    {
        var results=UpdateCheckTests.Results(nameof(ItemPreview)); var cached=Cached(s); var (answer,began)=Unfinished();
        var shown=await UiWait.Opened<HealthActivity>(s.Runner,()=>s.Main.StartActivity(new Intent(s.Main,typeof(HealthActivity))));
        try {
            await s.Until(()=>shown.HasWindowFocus,"another screen"); Show(s,shown,answer); var read=await StageLimit.Run("first bytes",token=>began.WaitAsync(token));
            shown=await UiWait.Opened<HealthActivity>(s.Runner,shown.Recreate);
            await s.Until(()=>shown.HasWindowFocus && read.IsCancellationRequested && cached()==0 && results().Length==2 && Screen.Sheet<TextView>(Resource.Id.preview_line)==null,"the preview ended with its screen");
            Logged(results,Started,LogLine.Stopped+"|");
        } finally { s.Do(shown.Finish); await s.Until(()=>s.Main.HasWindowFocus,"back on the page"); }
    }

    /// <summary>Notices a refusal without its sentence, and a reason with the file's path that reaches the log.</summary>
    private static async Task Refusal(Screen s)
    {
        var results=UpdateCheckTests.Results(nameof(ItemPreview)); var cached=Cached(s); var reply=Screen.Failure(ApiResult.Failed) with { Reason=Location };
        Show(s,s.Main,(_,_)=>Task.FromResult(reply)); await Says(s,ScreenHost.Failure(reply));
        s.Do(()=>Check.Require(Screen.Sheet<ImageView>(Resource.Id.preview_page)==null && cached()==0,"A refusal shows a page or made a file")); Logged(results,Started,ApiResult.Failed+"|"+TextKey.RequestFailed); await Close(s);
    }

    /// <summary>Notices a failed preview without Retry, a Retry that asks for nothing or more than once, an old reason or button beside the page, and a second failure without its own Retry.</summary>
    private static async Task Again(Screen s)
    {
        var results=UpdateCheckTests.Results(nameof(ItemPreview)); var cached=Cached(s); var refused=Screen.Failure(ApiResult.Failed); int asked=0; var pdf=Pdf(Document(200,100,Color.Red));
        Button[] Offered()=>Screen.Sheet<LinearLayout>(Resource.Id.sheet_actions) is {} bar ? [..UiWait.Tree(bar).OfType<Button>()] : [];
        Show(s,s.Main,(send,token)=>++asked<3 ? Task.FromResult(refused) : pdf(send,token));
        for(int failed=1;failed<3;failed++) {
            await s.Until(()=>asked==failed && results().Length==2*failed && Offered() is [var one] && one.Text==ClientText.Get(ClientKey.Retry),"Retry after failure "+failed); await Says(s,ScreenHost.Failure(refused));
            s.Do(()=>Check.Require(Offered()[0].PerformClick(),"Retry"));
        }
        await Says(s,ClientText.Format(ClientKey.FilesPageCount,1)); s.Do(()=>Check.Require(asked==3 && Drawn()!=null && Offered().Length==0 && cached()==0,"The page came with an old button, or left its file"));
        var end=ApiResult.Failed+"|"+TextKey.RequestFailed; Logged(results,Started,end,Started,end,Started,ApiResult.Ok+"|"); await Close(s);
    }

    /// <summary>Notices a broken document that ends the app, says nothing, shows Android's own words or leaves its file.</summary>
    private static async Task BrokenPdf(Screen s)
    {
        var results=UpdateCheckTests.Results(nameof(ItemPreview)); var cached=Cached(s);
        Show(s,s.Main,Pdf("This is no PDF"u8.ToArray())); await Says(s,InlineFolderLoad.General);
        s.Do(()=>Check.Require(Screen.Sheet<ImageView>(Resource.Id.preview_page)==null && cached()==0,"A broken document shows a page or left its file"));
        var lines=results(); Check.Require(lines.Length==2 && lines[0]==Started && !lines[1].StartsWith(ApiResult.Ok+"|"),"Log: "+string.Join(" / ",lines)); await Close(s);
    }

    /// <summary>Notices a video that cannot be opened and ends the app, says nothing, leaves its buttons, has no Retry or one failure for two, or puts its address into the log. Nothing listens at the address. It names a playlist, because Android reports that failure at once; for any other video it first tries again for half a minute.</summary>
    private static async Task DeadVideo(Screen s)
    {
        var results=UpdateCheckTests.Results(nameof(ItemPreview));
        Show(s,s.Main,(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new PreviewResult(PreviewResult.Video,"https://"+Dead+"/clip.m3u8")))); await s.Until(()=>results().Length==2,"the end of the first try"); await Says(s,InlineFolderLoad.General);
        Button Retry()=>UiWait.Tree(Screen.Sheet<LinearLayout>(Resource.Id.sheet_actions)).OfType<Button>().Single();
        void Ended()=>Check.Require(Screen.Sheet<VideoView>(Resource.Id.preview_video)==null && Screen.Sheet<LinearLayout>(Resource.Id.sheet_actions).ChildCount==1 && Retry().Text==ClientText.Get(ClientKey.Retry),"The dead video is still offered, or has no Retry");
        s.Do(()=>{ Ended(); Retry().PerformClick(); }); await s.Until(()=>results().Length==4,"the end of the second try"); await Says(s,InlineFolderLoad.General); s.Do(Ended);
        var lines=results(); Logged(results,Started,lines[1],Started,lines[3]);
        foreach(var end in new[]{lines[1],lines[3]}) Check.Require(end.StartsWith(ApiResult.Failed+"|") && end.Length>ApiResult.Failed.Length+1,"The log lacks Android's codes: "+end);
        await Close(s);
    }
}
