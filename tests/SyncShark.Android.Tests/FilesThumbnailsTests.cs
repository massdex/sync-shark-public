using System.Text.Json;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Screen = SyncShark.Android.Tests.FilesPageTests.Screen;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Tests;

/// <summary>The small pictures in the rows of Files: which rows are asked, when, and what a row shows. The rows stand in a list of their own, without the page. Every wait is one of <see cref="UiWait"/>, which <see cref="StageLimit"/> ends.</summary>
internal static class FilesThumbnailsTests
{
    internal static readonly Func<Screen,Task>[] Cases=[OnlySeenRows,OneBatchAtATime,LateAnswer,ReplacedItem,SignReturns,Unreadable,FailedBatch,AnotherFolder,PageAway];
    private const string Account="account-one";
    private static readonly string Red=Jpeg();
    private static string Jpeg()
    {
        using var image=Bitmap.CreateBitmap(64,64,Bitmap.Config.Argb8888!)!; image.EraseColor(Color.Red);
        using var bytes=new MemoryStream(); image.Compress(Bitmap.CompressFormat.Jpeg!,100,bytes); return Convert.ToBase64String(bytes.ToArray());
    }
    private static Target Row(string name,bool picture=true,string rev="1")=>new(new(name,false,1,Id:"id:"+name,Rev:rev,Thumbnail:picture),"",name);
    private static Target[] Many(string prefix="",int count=1000)=>[..Enumerable.Range(0,count).Select(i=>Row(prefix+i.ToString("D4")))];

    /// <summary>One list of rows with pictures, and the stand-in for the host that answers them.</summary>
    private sealed class Rows
    {
        internal readonly ListView List;
        internal readonly FilesThumbnails Pictures;
        /// <summary>Each batch: what it asked, its token, and which marked rows were on screen at that moment.</summary>
        internal readonly List<(ItemThumbnails Input,CancellationToken Token,string[] Seen)> Asked=[];
        /// <summary>Gives the pictures of a batch; they arrive on a worker thread, as they do from the host.</summary>
        internal Func<ItemThumbnails,Task<(string Status,Thumbnail[] Pictures)>> Answer=input=>Task.FromResult((ApiResult.Ok,All(input)));
        internal (string Reason,Action Retry)? Failure;
        internal int Running,Most;
        private readonly Screen s;
        private readonly FilesRows table;
        internal Rows(Screen s,Target[] rows)
        {
            this.s=s; ListView list=null!; FilesThumbnails pictures=null!; FilesRows made=null!;
            s.Do(()=>{
                s.Main.StartPage(nameof(FilesThumbnailsTests),false); list=new ListView(s.Main);
                s.Main.Page.AddView(list,ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.MatchParent);
                pictures=new(s.Main,list,Account,Call,failure=>Failure=failure);
                made=new(s.Main,_=>{},new(s.Main,list,null,"",path=>new(path,""),Call,()=>[],()=>{})) { Pictures=pictures }; list.Adapter=made;
            });
            (List,Pictures,table)=(list,pictures,made); Show(rows);
        }
        internal static Thumbnail[] All(ItemThumbnails input)=>[..input.Paths.Select(path=>new Thumbnail(path,Red))];
        private async Task<ApiResult> Call(string method,object input,CancellationToken token,Func<JsonElement,Task>? frame)
        {
            var batch=(ItemThumbnails)input;
            Check.Require(method==ScreenHost.Method(nameof(ItemThumbnails)) && batch is { Account:Account,Size:ThumbnailSize.List } && token.CanBeCanceled,"Wrong request for pictures");
            Asked.Add((batch,token,Seen)); Most=Math.Max(Most,++Running);
            try {
                var (status,pictures)=await Answer(batch);
                await Task.Run(async()=>{ foreach(var picture in pictures) await frame!(JsonSerializer.SerializeToElement(picture,JsonSerializerOptions.Web)); });
                return status==ApiResult.Ok ? new(status) : Screen.Failure(status);
            } finally { Running--; }
        }
        private IEnumerable<(View Row,Target Target)> Held=>Enumerable.Range(0,List.ChildCount).Select(i=>(((ViewGroup)List.GetChildAt(i)!).GetChildAt(0)!,table[List.FirstVisiblePosition+i]));
        private string[] Seen=>[..Held.Where(r=>r.Target.Item.Thumbnail).Select(r=>r.Target.Path)];
        internal ImageView Icon(string name)=>Held.Single(r=>r.Target.Path==name).Row.FindViewById<ImageView>(Resource.Id.row_icon)!;
        /// <summary>The names of the rows on screen whose icon is the red picture in its own colours.</summary>
        internal string[] Pictured=>[..Held.Where(r=>IsRed(r.Row.FindViewById<ImageView>(Resource.Id.row_icon)!)).Select(r=>r.Target.Path)];
        private static bool IsRed(ImageView icon)
        {
            if(icon.ImageTintList!=null || icon.Drawable is not BitmapDrawable { Bitmap:{} image }) return false;
            var middle=image.GetPixel(image.Width/2,image.Height/2); return Color.GetRedComponent(middle)>200 && Color.GetGreenComponent(middle)<60;
        }
        internal void Show(Target[] rows)=>s.Do(()=>table.Update(List,rows));
        internal Task Until(Func<bool> ready,string step)=>s.Until(()=>!List.IsLayoutRequested && List.ChildCount!=0 && ready(),step);
        /// <summary>Waits until every marked row on screen, and no other row, has its picture.</summary>
        internal Task Filled(string step)=>Until(()=>Running==0 && Seen.Length!=0 && Pictured.SequenceEqual(Seen),step);
        internal async Task Scroll(int to)
        {
            s.Do(()=>List.SetSelection(to)); await Until(()=>List.FirstVisiblePosition==to,"scrolled to "+to); s.Runner.WaitForIdleSync();
        }
        /// <summary>Holds the answers until the returned source ends; the case lets go of it in any event.</summary>
        internal TaskCompletionSource Hold()
        {
            var gate=new TaskCompletionSource(); s.Closing+=()=>gate.TrySetResult();
            Answer=async input=>{ await gate.Task; return (ApiResult.Ok,All(input)); }; return gate;
        }
    }

    /// <summary>Notices a request for the whole folder, for rows that are not on screen, for unmarked files, and a second request for a row that has its picture.</summary>
    private static async Task OnlySeenRows(Screen s)
    {
        var rows=Many(); for(int i=0;i<rows.Length;i+=3) rows[i]=Row(rows[i].Path,false);
        var list=new Rows(s,rows); await list.Filled("first pictures");
        await list.Scroll(500); await list.Filled("pictures after scrolling");
        s.Do(()=>{
            Check.Require(list.Asked.Count>=2 && list.Asked.All(a=>a.Input.Paths.Length!=0 && a.Input.Paths.All(path=>a.Seen.Contains(path))),"A row was asked that was not on screen, or not marked");
            var asked=list.Asked.SelectMany(a=>a.Input.Paths).ToArray();
            Check.Require(asked.Distinct().Count()==asked.Length && asked.Length<rows.Length/2,"Rows were asked again, or the whole folder: "+asked.Length);
        });
        int batches=list.Asked.Count; list.Show(rows); await list.Filled("the same rows again");
        s.Do(()=>Check.Require(list.Asked.Count==batches,"The same rows were asked again"));
    }

    /// <summary>Notices a batch for each scroll, two batches side by side, and rows passed over during a batch that are asked although they have left.</summary>
    private static async Task OneBatchAtATime(Screen s)
    {
        var list=new Rows(s,[]); var gate=list.Hold(); list.Show(Many());
        await list.Until(()=>list.Asked.Count==1,"first batch"); await list.Scroll(500); await list.Scroll(900);
        s.Do(()=>Check.Require(list.Asked.Count==1,"A second batch started beside the first")); s.Do(gate.SetResult);
        await list.Filled("pictures of the last place");
        s.Do(()=>Check.Require(list.Asked.Count==2 && list.Most==1 && list.Asked[1].Input.Paths.SequenceEqual(list.Asked[1].Seen) && list.Asked[1].Seen.Contains("0900"),"The next batch is not what is on screen"));
    }

    /// <summary>Notices an answer that is put on whatever item its row shows by then.</summary>
    private static async Task LateAnswer(Screen s)
    {
        var list=new Rows(s,[]); var first=list.Hold(); list.Show(Many());
        await list.Until(()=>list.Asked.Count==1,"first batch"); await list.Scroll(500);
        var second=list.Hold(); s.Do(first.SetResult); await list.Until(()=>list.Asked.Count==2,"second batch");
        s.Do(()=>Check.Require(list.Pictured.Length==0,"A late answer stands on another item: "+string.Join(", ",list.Pictured)));
        s.Do(second.SetResult); await list.Filled("own pictures");
    }

    /// <summary>Notices a picture of the earlier version on a file that was replaced under the same path while its batch ran.</summary>
    private static async Task ReplacedItem(Screen s)
    {
        var list=new Rows(s,[]); var first=list.Hold(); list.Show([Row("a"),Row("b")]);
        await list.Until(()=>list.Asked.Count==1,"first batch");
        list.Show([Row("a"),Row("b",rev:"2")]); await list.Until(()=>true,"new version in the list");
        var second=list.Hold(); s.Do(first.SetResult); await list.Until(()=>list.Asked.Count==2,"batch for the new version");
        s.Do(()=>Check.Require(list.Pictured.SequenceEqual(["a"]) && list.Asked[1].Input.Paths.SequenceEqual(["b"]),"The old picture stands on the new version, or the wrong rows were asked"));
        s.Do(second.SetResult); await list.Filled("both pictures");
    }

    /// <summary>Notices a picture, or a sign without its colour, that stays when the row gets an item without a picture.</summary>
    private static async Task SignReturns(Screen s)
    {
        var list=new Rows(s,[Row("plain.txt",false)]); int tint=0; await list.Until(()=>true,"sign");
        s.Do(()=>tint=list.Icon("plain.txt").ImageTintList!.DefaultColor);
        list.Show([Row("a.jpg")]); await list.Filled("picture");
        list.Show([Row("plain.txt",false)]); await list.Until(()=>true,"sign again");
        s.Do(()=>{
            using var sign=ActivityIcon.Sign(s.Main,GlyphPaths.For(FileTypes.FromExtension(".txt"))); var icon=list.Icon("plain.txt");
            Check.Require(icon.ImageTintList?.DefaultColor==tint && icon.Drawable is BitmapDrawable shown && shown.Bitmap!.SameAs(sign.Bitmap),"The sign or its colour did not come back");
        });
    }

    /// <summary>Notices pictures matched by their order, and one without a readable picture that stops the others, loses its sign or is asked again and again.</summary>
    private static async Task Unreadable(Screen s)
    {
        var list=new Rows(s,[]); string?[] sent=[null,"AQ==","!",Red];
        list.Answer=input=>Task.FromResult((ApiResult.Ok,input.Paths.Select((path,i)=>new Thumbnail(path,sent[i])).Reverse().ToArray()));
        list.Show([Row("a"),Row("b"),Row("c"),Row("d")]); await list.Until(()=>list.Pictured.Length!=0,"the good picture"); s.Runner.WaitForIdleSync();
        s.Do(()=>Check.Require(list.Pictured.SequenceEqual(["d"]) && list.Asked.Count==1 && list.Failure==null &&
            new[]{"a","b","c"}.All(name=>list.Icon(name) is { ImageTintList:not null,Drawable:not null }),"Unreadable pictures changed other rows, or were asked again"));
    }

    /// <summary>Notices a failure without its reason or log line, one that scrolling sends again, and a Retry that asks more than the pictures on screen, or more than once.</summary>
    private static async Task FailedBatch(Screen s)
    {
        var logged=UpdateCheckTests.Results(nameof(ItemThumbnails)); var list=new Rows(s,[]);
        list.Answer=_=>Task.FromResult((ApiResult.Failed,Array.Empty<Thumbnail>())); list.Show(Many());
        await list.Until(()=>list.Failure!=null,"failed batch"); await list.Scroll(500);
        s.Do(()=>Check.Require(list.Asked.Count==1 && list.Failure?.Reason==Screen.Reason && list.Pictured.Length==0,"Scrolling asked again after a failure, or the reason is missing"));
        Check.Require(logged().Length==1,"The failed batch is not in the log once");
        list.Answer=input=>Task.FromResult((ApiResult.Ok,Rows.All(input))); s.Do(()=>list.Failure!.Value.Retry());
        await list.Filled("pictures after Retry");
        s.Do(()=>Check.Require(list.Failure==null && list.Asked.Count==2 && list.Asked[1].Input.Paths.SequenceEqual(list.Asked[1].Seen),"Retry did not ask once for the rows on screen"));
    }

    /// <summary>Notices a batch that outlives its folder, one that keeps the next folder waiting, and a failure that the next folder inherits.</summary>
    private static async Task AnotherFolder(Screen s)
    {
        var list=new Rows(s,[]); var gate=list.Hold(); list.Show(Many("old"));
        await list.Until(()=>list.Asked.Count==1,"batch of the old folder");
        list.Answer=_=>Task.FromResult((ApiResult.Failed,Array.Empty<Thumbnail>()));
        s.Do(()=>{ list.Pictures.Cancel(true); Check.Require(list.Asked[0].Token.IsCancellationRequested,"The batch of the old folder still runs"); }); list.Show(Many("new"));
        await list.Until(()=>list.Failure!=null,"failed batch of the new folder"); s.Do(gate.SetResult); s.Runner.WaitForIdleSync();
        await list.Until(()=>list.Running==0,"end of the old batch");
        s.Do(()=>Check.Require(list.Failure!=null && list.Asked.Count==2 && list.Pictured.Length==0,"The old batch changed the new folder"));
        list.Answer=input=>Task.FromResult((ApiResult.Ok,Rows.All(input)));
        s.Do(()=>{ list.Pictures.Cancel(true); Check.Require(list.Failure==null,"The failure outlived its folder"); }); list.Show(Many("next"));
        await list.Filled("pictures of the next folder");
    }

    /// <summary>Notices a batch that starts while the page is away, because its list is laid out once more, and rows that never ask again once it is back.</summary>
    private static async Task PageAway(Screen s)
    {
        var list=new Rows(s,[]); s.Do(()=>list.Pictures.Cancel(false)); list.Show(Many()); await list.Until(()=>true,"rows of a page that is away");
        await list.Scroll(500); s.Do(()=>Check.Require(list.Asked.Count==0,"A page that is away asked for pictures"));
        s.Do(()=>{ list.Pictures.Cancel(true); list.List.InvalidateViews(); }); await list.Filled("pictures after the return");
    }
}
