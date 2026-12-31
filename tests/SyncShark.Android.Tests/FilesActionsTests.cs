using System.Text.Json;
using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Screen = SyncShark.Android.Tests.FilesPageTests.Screen;

namespace SyncShark.Android.Tests;

/// <summary>The actions of the Files page: what is offered, what is sent, what is said about it, and what outlives the screen.</summary>
internal static class FilesActionsTests
{
    internal static readonly Func<Screen,Task>[] Cases=[OpensPlace,Ticks,HeldRow,Delete,DeleteNeedsVersion,Move,RenamedDestination,SearchInFolder,TopFolder,Rename,LostDestination,SaysWhy,LinksAndRetry,GoneAccount,LinkElsewhere,DeleteElsewhere,FeedOver,TwoAtOnce,Deleted,Restores,LatePage,DeleteAgain,RestoreAgain,SameDestinationAgain,Repaints,ManyJobs,OpenSheet,ClipFault,Downloads,Uploads,LateUpload,Versions,Previewed];
    private const string First="First account",Second="Second account",Link="https://example.invalid/a";
    private static string T(ClientKey key)=>ClientText.Get(key);
    private static string Totals(ClientKey label,int done,int failed,int unknown,int cancelled)=>ClientText.Format(ClientKey.FilesActionTotals,T(label),done,failed,unknown,cancelled);
    private static FolderChild Item(string name,bool folder=false,string? folderOf=null)=>new(name,folder,folder ? null : 1,Folder:folderOf,Id:"id:"+name,Rev:folder ? null : "rev"+name);
    private static Func<object,Func<FolderChild[],Task>,Task<ApiResult>> Lists(Func<string,FolderChild[]> rows)=>async(input,page)=>{
        if(input is FolderChildren list) await page(rows(list.Path)); return Screen.Reply(input); };

    private static LinearLayout Bar(Screen s)=>s.Find<LinearLayout>(Resource.Id.files_bar);
    private static LinearLayout Jobs(Screen s)=>s.Find<LinearLayout>(Resource.Id.files_jobs);
    private static string Buttons(View form)=>string.Join("|",UiWait.Tree(form).OfType<Button>().Select(b=>b.Text));
    private static string Labels(params ClientKey[] keys)=>string.Join("|",keys.Select(T));
    private static View Row(Screen s,string name)
    {
        int at=Enumerable.Range(0,s.Table.Count).First(i=>s.Table[i].Item.Name==name);
        return ((ViewGroup)s.List.GetChildAt(at-s.List.FirstVisiblePosition)!).GetChildAt(0)!;
    }
    private static void Hold(Screen s,string name)=>s.Do(()=>Check.Require(Row(s,name).PerformLongClick(),"long press "+name));
    private static void Press(Screen s,View form,ClientKey label)=>s.Do(()=>Check.Require(UiWait.Tree(form).OfType<Button>().Single(b=>b.Text==T(label)).PerformClick(),"press "+label));
    private static async Task<View> Sheet(Screen s,Action open)
    {
        s.Do(open); View sheet=null!;
        await s.Until(()=>(sheet=WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.FindViewById(Resource.Id.sheet_actions)?.IsShown==true)!)!=null,"sheet");
        return sheet;
    }
    /// <summary>Opens the sheet of one row and, when a label is given, picks it there.</summary>
    private static async Task<string> Details(Screen s,string name,ClientKey? pick=null)
    {
        var sheet=await Sheet(s,()=>Check.Require(Row(s,name).FindViewById(Resource.Id.activity_menu)!.PerformClick(),"dots of "+name)); var offers="";
        s.Do(()=>offers=string.Join("|",UiWait.Tree(sheet.FindViewById(Resource.Id.sheet_body)!).OfType<Button>().Skip(1).Select(b=>b.Text))); // The first button is the place of the item.
        if(pick is {} label) Press(s,sheet,label); else { s.Runner.SendKeyDownUpSync(Keycode.Back); await Closed(s); }
        return offers;
    }
    private static Task Closed(Screen s)=>s.Until(()=>s.Main.HasWindowFocus,"sheet closed");
    /// <summary>Answers a question box after reading it.</summary>
    private static async Task<string> Answer(Screen s,Action ask,bool yes,Action? first=null,ClientKey? pick=null)
    {
        first?.Invoke(); if(pick is {} label) { await s.Choose(label); ask=()=>{}; }
        var box=await Sheet(s,ask); var text="";
        s.Do(()=>{ text=box.FindViewById<TextView>(global::Android.Resource.Id.Message)!.Text!; Check.Require(box.FindViewById(yes ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2)!.PerformClick(),"answer"); });
        await Closed(s); return text;
    }
    private static Task Says(Screen s,params string[] totals)=>s.Until(()=>!s.Reading && Jobs(s).ChildCount==totals.Length &&
        totals.Select((text,i)=>Jobs(s).GetChildAt(i)!.FindViewById<TextView>(Resource.Id.row_title)!.Text==text).All(same=>same),string.Join(" / ",totals));
    private static Task<View> Job(Screen s,int at=0)=>Sheet(s,()=>Jobs(s).GetChildAt(at)!.PerformClick());
    private static string Texts(View sheet)=>string.Join("|",UiWait.Tree(sheet.FindViewById(Resource.Id.sheet_body)!).OfType<TextView>().Select(v=>v.Text));
    private static string Offers(View sheet)=>Buttons(sheet.FindViewById(Resource.Id.sheet_actions)!);
    private static async Task Leave(Screen s) { s.Runner.SendKeyDownUpSync(Keycode.Back); await Closed(s); }
    /// <summary>The names of the rows on screen that show a tick.</summary>
    private static void Marked(Screen s,string names)=>s.Do(()=>{
        var seen=string.Join("|",Enumerable.Range(0,s.List.ChildCount).Where(i=>s.List.GetChildAt(i)!.FindViewById<CheckBox>(global::Android.Resource.Id.Checkbox) is { Checked:true,Visibility:ViewStates.Visible }).Select(i=>s.Table[i+s.List.FirstVisiblePosition].Item.Name));
        Check.Require(seen==names,"ticked "+seen+", not "+names);
    });
    /// <summary>Whether the waiting items can be moved to the place on screen.</summary>
    private static bool Here(Screen s)=>UiWait.Tree(Bar(s)).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesMoveHere)).Enabled;
    private static async Task<EditText> NameBox(Screen s,string item)
    {
        await Details(s,item,ClientKey.Rename); EditText box=null!; await s.Until(()=>(box=Screen.Sheet<EditText>(Resource.Id.picker_child_name))!=null,"name box"); return box;
    }
    private static async Task Named(Screen s,string item,string name)
    {
        var box=await NameBox(s,item); s.Do(()=>{ box.Text=name; Screen.Sheet<Button>(global::Android.Resource.Id.Button1).PerformClick(); }); await Closed(s);
    }
    /// <summary>Answers every action with the given ends, by path.</summary>
    private static Func<object,Func<ItemOutcome,Task>,CancellationToken,Task<ApiResult>> Ends(params ItemOutcome[] ends)=>async(input,output,_)=>{
        var items=(IFileSelection)input; for(int i=0;i<items.Count;i++) await output(ends.Single(e=>e.Path==items.PathAt(i))); return new(ApiResult.Partial); };
    private static Func<object,Func<ItemOutcome,Task>,CancellationToken,Task<ApiResult>> Done=>async(input,output,_)=>{
        var items=(IFileSelection)input; for(int i=0;i<items.Count;i++) await output(new(items.PathAt(i),ApiResult.Ok)); return new(ApiResult.Ok); };

    /// <summary>The place in the sheet of a found item opens the folder it lies in, and Back leads to where the user was. Notices a press that opens another folder, keeps the search or the sheet, is no place visited, or is not in the log once.</summary>
    private static async Task OpensPlace(Screen s)
    {
        s.Answer=async(input,page)=>{ if(input is FolderChildren list) await page(list.Path=="" ? [Item("In",true)] : [Item("hit"),Item("other")]); if(input is ItemSearch) await page([Item("hit",false,"In")]); return Screen.Reply(input); };
        await s.Open(First); await s.Shows("In",""); s.Submit("hit"); await s.Shows("hit",""); s.Sent.Clear(); var logged=FilesPageTests.Presses();
        var sheet=await Sheet(s,()=>Row(s,"hit").FindViewById(Resource.Id.activity_menu)!.PerformClick());
        s.Do(()=>Check.Require(UiWait.Tree(sheet).OfType<Button>().Single(b=>b.Text==First+"/In").PerformClick(),"the place of the item")); await Closed(s); await s.Shows("hit|other","");
        s.Do(()=>Check.Require(s.Sent is [FolderChildren { Path:"In" }] && s.Crumbs.EndsWith(First+"|In") && s.Results=="","Another place, or the search is still there: "+s.Crumbs)); Check.Require(logged().SequenceEqual([FilesPageTests.Press(nameof(ClientKey.FilesLocation))]),"The press is not in the log once: "+string.Join(", ",logged()));
        s.Back(true); await s.Shows("In","");
    }

    /// <summary>Ticks belong to items, not to places in the list; they survive scrolling and a new read, and Back takes them away first.</summary>
    private static async Task Ticks(Screen s)
    {
        FolderChild[] rows=[..Enumerable.Range(0,60).Select(i=>Item(i.ToString("D2")))]; s.Answer=Lists(_=>rows);
        await s.Open(First); await s.Until(()=>!s.Reading && s.Table.Count==60 && s.List.ChildCount!=0,"list");
        Hold(s,"00"); s.Tap("01");
        Marked(s,"00|01"); s.Do(()=>Check.Require(s.Main.Title==ClientText.Format(ClientKey.FilesSelected,2) && Buttons(Bar(s))==Labels(ClientKey.FilesMove,ClientKey.Copy,ClientKey.FilesDelete),"Wrong selection bar"));
        s.Do(()=>s.List.SetSelection(40)); await s.Until(()=>s.List.FirstVisiblePosition==40 && !s.List.IsLayoutRequested,"scrolled away"); Marked(s,"");
        s.Do(()=>s.List.SetSelection(0)); await s.Until(()=>s.List.FirstVisiblePosition==0 && !s.List.IsLayoutRequested,"scrolled back"); Marked(s,"00|01");
        // Another file has the path of the second tick now: that tick is gone.
        rows[1]=rows[1] with { Id="id:other" }; s.Do(()=>{ s.Page.Stop(); s.Page.Open(); }); await s.Until(()=>!s.Reading && !s.List.IsLayoutRequested,"read again");
        Marked(s,"00"); s.Do(()=>Check.Require(s.Main.Title==ClientText.Format(ClientKey.FilesSelected,1),"The number of ticks is old"));
        s.Back(true); UiWait.Rest(s.Runner); Marked(s,""); s.Do(()=>Check.Require(s.Main.Title==T(ClientKey.FilesTab) && !Bar(s).IsShown && s.Crumbs.EndsWith(First),"Back did not only end the selection"));
        Hold(s,"00"); await s.Choose(ClientKey.SelectAll); s.Do(()=>Check.Require(s.Main.Title==ClientText.Format(ClientKey.FilesSelected,60),"Select all")); s.Back(true);
    }

    /// <summary>Nothing goes out without a yes; the question says how many, where, and where they go; then exactly the ticked items are sent, once.</summary>
    private static async Task Delete(Screen s)
    {
        s.Answer=Lists(_=>[Item("a"),Item("b",true),Item("c")]); s.Act=Done;
        await s.Open(First); await s.Shows("b|a|c",""); Hold(s,"a"); s.Tap("b"); s.Sent.Clear();
        void Ask()=>Check.Require(UiWait.Tree(Bar(s)).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesDelete)).PerformClick(),"delete");
        var question=await Answer(s,Ask,false); Check.Require(question==ClientText.Format(ClientKey.FilesDeleteQuestion,2,First),question);
        s.Do(()=>Check.Require(s.Sent.Count==0 && s.Main.Title==ClientText.Format(ClientKey.FilesSelected,2),"No is not no"));
        await Answer(s,Ask,true); await Says(s,Totals(ClientKey.FilesDelete,2,0,0,0));
        var sent=s.Sent.OfType<ItemDelete>().Single();
        Check.Require(sent.Account=="account-one" && sent.Items.SequenceEqual([new LiveItem("a","id:a","reva"),new LiveItem("b","id:b")]),"Not the ticked items were sent");
        Check.Require(s.Sent.OfType<FolderChildren>().Count()==1 && s.Sent.Count==2,"The folder was not read once afterwards"); s.Do(()=>Check.Require(s.Main.Title==T(ClientKey.FilesTab),"The selection stayed"));
        // One item, from its own sheet; and Dismiss takes the result away.
        Check.Require(await Details(s,"c")==Labels(ClientKey.FilesOnline,ClientKey.FilesLink,ClientKey.FilesDownload,ClientKey.Rename,ClientKey.FilesMove,ClientKey.Copy,ClientKey.FilesDelete,ClientKey.FilesVersions),"Wrong offers for one file");
        Press(s,await Sheet(s,()=>Jobs(s).GetChildAt(0)!.PerformClick()),ClientKey.FilesDismiss); await Says(s);
    }

    /// <summary>Delete is offered only when each chosen file has its version; a folder needs none, and the other actions stay.</summary>
    private static async Task DeleteNeedsVersion(Screen s)
    {
        s.Answer=Lists(_=>[Item("a"),Item("b",true),Item("c") with { Rev=null }]);
        await s.Open(First); await s.Shows("b|a|c","");
        Check.Require(await Details(s,"c")==Labels(ClientKey.FilesOnline,ClientKey.FilesLink,ClientKey.FilesDownload,ClientKey.Rename,ClientKey.FilesMove,ClientKey.Copy,ClientKey.FilesVersions),"Wrong offers for a file without its version");
        Hold(s,"a"); s.Tap("b"); s.Do(()=>Check.Require(Buttons(Bar(s))==Labels(ClientKey.FilesMove,ClientKey.Copy,ClientKey.FilesDelete),"No Delete for a file with its version and a folder"));
        s.Tap("c"); s.Do(()=>Check.Require(Buttons(Bar(s))==Labels(ClientKey.FilesMove,ClientKey.Copy),"Wrong actions once a file without its version is chosen too")); s.Back(true);
    }

    /// <summary>Moved items wait for a folder that can take them, keep waiting when the phone is turned, and are sent once with the folder's ID.</summary>
    private static async Task Move(Screen s)
    {
        s.Answer=Lists(path=>path switch { ""=>[Item("A",true),Item("B",true),Item("top")],"A"=>[Item("Deep",true),Item("x")],_=>[] }); s.Act=Done;
        await s.Open(First); await s.Shows("A|B|top",""); Hold(s,"A"); s.Tap("top"); Press(s,Bar(s),ClientKey.FilesMove);
        s.Do(()=>Check.Require(s.Find<TextView>(Resource.Id.files_waiting).Text==ClientText.Format(ClientKey.FilesPending,2,First) && Here(s) && s.Main.Title==T(ClientKey.FilesTab),"The items do not wait"));
        s.Tap("A"); await s.Shows("Deep|x",""); s.Do(()=>Check.Require(!Here(s),"A folder can go into itself"));
        s.Tap("Deep"); await s.Shows("",T(ClientKey.FilesEmpty)); s.Do(()=>Check.Require(!Here(s),"A folder can go below itself"));
        s.Back(true); await s.Shows("Deep|x",""); s.Back(true); await s.Shows("A|B|top","");
        s.Back(true); await s.Shows(First+"|"+Second+"|Third account",""); s.Do(()=>Check.Require(!Here(s),"All accounts can take items"));
        s.Tap(Second); await s.Shows("A|B|top",""); s.Do(()=>Check.Require(!Here(s),"Another account can take the items"));
        s.Do(()=>{ s.Page.Stop(); s.Page=new(s.Main,null,s.Request); }); await s.Open(First); await s.Shows("A|B|top",""); s.Do(()=>Check.Require(Here(s),"The items no longer wait on a new page"));
        // The top folder already holds both: nothing is sent, and the page says so.
        s.Sent.Clear(); Press(s,Bar(s),ClientKey.FilesMoveHere); s.Do(()=>Check.Require(s.Sent.Count==0 && s.Banner==ClientText.Format(ClientKey.FilesNoMove,2) && !Bar(s).IsShown,"Items were moved to where they are"));
        Hold(s,"A"); s.Tap("top"); Press(s,Bar(s),ClientKey.Copy); s.Tap("B"); await s.Shows("",T(ClientKey.FilesEmpty)); s.Sent.Clear();
        Press(s,Bar(s),ClientKey.FilesCopyHere); await Says(s,Totals(ClientKey.Copy,2,0,0,0));
        var sent=(ItemMove)s.Sent[0]; var to=new LiveItem("B","id:B");
        Check.Require(sent.Copy==true && sent.Moves.SequenceEqual([new(new("A","id:A"),to,"A"),new(new("top","id:top","revtop"),to,"top")]) && s.Sent.Count==2,"Wrong copy, a lookup, or no read afterwards");
        s.Do(()=>Check.Require(FilesJobs.Waiting==null && s.Banner=="","The items still wait"));
    }

    /// <summary>The user opened folder A; by the time of Move here another folder has its path. The items go to the one that was opened.</summary>
    private static async Task RenamedDestination(Screen s)
    {
        s.Answer=Lists(path=>path=="" ? [Item("A",true),Item("top")] : []); s.Act=Done;
        await s.Open(First); await s.Shows("A|top",""); await Details(s,"top",ClientKey.FilesMove); await Closed(s); s.Tap("A"); await s.Shows("",T(ClientKey.FilesEmpty));
        // A new page takes over inside A.
        s.Answer=Lists(path=>path switch { ""=>[Item("A",true) with { Id="id:impostor" },Item("top")],"A"=>[Item("Deep",true)],_=>[] });
        using var state=new global::Android.OS.Bundle(); s.Do(()=>{ s.Page.Stop(); state.PutAll(s.Page.Store()); s.Page=new(s.Main,state,s.Request); s.Page.Open(); }); await s.Shows("Deep",""); s.Sent.Clear();
        Press(s,Bar(s),ClientKey.FilesMoveHere); await Says(s,Totals(ClientKey.FilesMove,1,0,0,0));
        Check.Require(s.Sent[0] is ItemMove { Moves:[{ ToParent.Id:"id:A" }] },"The destination is not the folder that was opened");
        // The impostor is another folder: opened by its row it has its own ID, and on the way back no ID is taken from an earlier visit.
        s.Act=(input,output,stop)=>input is ItemStat ? Task.FromResult(new ApiResult(ApiResult.Ok,new ItemMetadata("A","id:now",null,true,null,null,null))) : Done(input,output,stop);
        s.Back(true); await s.Shows("A|top",""); await Details(s,"top",ClientKey.Copy); await Closed(s); s.Tap("A"); await s.Shows("Deep",""); s.Sent.Clear();
        Press(s,Bar(s),ClientKey.FilesCopyHere); await Says(s,Totals(ClientKey.FilesMove,1,0,0,0),Totals(ClientKey.Copy,1,0,0,0));
        Check.Require(s.Sent[0] is ItemMove { Moves:[{ ToParent.Id:"id:impostor" }] },"An earlier visit gave the ID");
        s.Back(true); await s.Shows("A|top",""); await Details(s,"top",ClientKey.Copy); await Closed(s); s.Tap("A"); await s.Shows("Deep",""); s.Tap("Deep"); await s.Shows("",T(ClientKey.FilesEmpty)); s.Back(true); await s.Shows("Deep",""); s.Sent.Clear();
        Press(s,Bar(s),ClientKey.FilesCopyHere); await Says(s,Totals(ClientKey.FilesMove,1,0,0,0),Totals(ClientKey.Copy,1,0,0,0),Totals(ClientKey.Copy,1,0,0,0));
        Check.Require(s.Sent[0] is ItemStat { Path:"A" } && s.Sent[1] is ItemMove { Moves:[{ ToParent.Id:"id:now" }] },"A folder that was not opened by its row was not looked up");
    }

    /// <summary>A search inside a folder that was opened by its row still knows that folder: a hit directly in it is renamed there, whatever has its path by now. A hit below it is looked up, and nothing can be put into a search.</summary>
    private static async Task SearchInFolder(Screen s)
    {
        var spelled="A"; s.Answer=async(input,page)=>{
            if(input is FolderChildren list) await page(list.Path=="" ? [Item("A",true),Item("top")] : [Item("x")]);
            if(input is ItemSearch) await page([Item("deep",false,"A/Sub"),Item("x",false,spelled)]); return Screen.Reply(input); };
        // Another folder has each path by now.
        s.Act=(input,output,stop)=>input is ItemStat ? Task.FromResult(new ApiResult(ApiResult.Ok,new ItemMetadata("","id:now",null,true,null,null,null))) : Done(input,output,stop);
        await s.Open(First); await s.Shows("A|top",""); await Details(s,"top",ClientKey.FilesMove); await Closed(s); s.Tap("A"); await s.Shows("x",""); s.Do(()=>Check.Require(Here(s),"The open folder takes nothing"));
        s.Submit("e"); await s.Shows("deep|x",""); s.Do(()=>Check.Require(!Here(s),"A search can take items"));
        var renamed=Totals(ClientKey.Rename,1,0,0,0);
        foreach(var done in new string[][]{[renamed],[renamed,renamed]}) {
            s.Sent.Clear(); spelled="a"; // for the read afterwards: Dropbox may spell the folder of a hit differently
            await Named(s,"x","y"); await s.Until(()=>s.Sent.OfType<ItemSearch>().Any(),"read again"); await Says(s,done); await s.Shows("deep|x","");
            Check.Require(s.Sent[0] is ItemMove { Moves:[{ ToParent:{ Path:"A",Id:"id:A" },Name:"y" }] } && !s.Sent.OfType<ItemStat>().Any(),"The search forgot which folder is open");
        }
        s.Sent.Clear(); await Named(s,"deep","y"); await Says(s,renamed,renamed,renamed);
        Check.Require(s.Sent[0] is ItemStat { Path:"A/Sub" } && s.Sent[1] is ItemMove { Moves:[{ ToParent:{ Path:"A/Sub",Id:"id:now" } }] },"A folder below the open one was not looked up");
        s.Back(true); await s.Shows("x",""); s.Do(()=>Check.Require(Here(s),"The folder takes nothing after the search"));
    }

    /// <summary>A new page that starts at all accounts does not take the folder of an earlier visit for the top folder.</summary>
    private static async Task TopFolder(Screen s)
    {
        s.Answer=Lists(path=>path=="" ? [Item("A",true)] : [Item("x")]);
        s.Act=(input,output,stop)=>input is ItemStat ? Task.FromResult(new ApiResult(ApiResult.Ok,new ItemMetadata("","id:top",null,true,null,null,null))) : Done(input,output,stop);
        await s.Open(First); await s.Shows("A",""); s.Tap("A"); await s.Shows("x",""); await Details(s,"x",ClientKey.FilesMove); await Closed(s);
        s.Back(true); await s.Shows("A",""); s.Back(true); await s.Shows(First+"|"+Second+"|Third account","");
        using var state=new global::Android.OS.Bundle(); s.Do(()=>{ s.Page.Stop(); state.PutAll(s.Page.Store()); s.Page=new(s.Main,state,s.Request); }); await s.Open(First); await s.Shows("A",""); s.Sent.Clear();
        Press(s,Bar(s),ClientKey.FilesMoveHere); await Says(s,Totals(ClientKey.FilesMove,1,0,0,0));
        Check.Require(s.Sent[0] is ItemStat { Path:"" } && s.Sent[1] is ItemMove { Moves:[{ ToParent:{ Path:"",Id:"id:top" } }] },"The top folder has the ID of another folder");
    }

    /// <summary>A search result is renamed in its own folder; a wrong name is refused in the box and an unchanged one is not sent.</summary>
    private static async Task Rename(Screen s)
    {
        s.Answer=async(input,page)=>{ if(input is FolderChildren) await page([Item("In",true)]); if(input is ItemSearch) await page([Item("hit",false,"In")]); return Screen.Reply(input); };
        s.Act=(input,output,stop)=>input is ItemStat ? Task.FromResult(new ApiResult(ApiResult.Ok,new ItemMetadata("In","id:In",null,true,null,null,null))) : Done(input,output,stop);
        await s.Open(First); await s.Shows("In",""); s.Submit("hit"); await s.Shows("hit",""); s.Sent.Clear();
        async Task<string> Type(string name)
        {
            var box=await NameBox(s,"hit"); var error="";
            s.Do(()=>{ Check.Require(box.Text=="hit","The box does not start with the old name"); box.Text=name; Screen.Sheet<Button>(global::Android.Resource.Id.Button1).PerformClick();
                error=UiWait.Tree(box.RootView!).OfType<Google.Android.Material.TextField.TextInputLayout>().Single().Error?.ToString() ?? ""; if(error!="") Screen.Sheet<Button>(global::Android.Resource.Id.Button2).PerformClick(); });
            await Closed(s); return error;
        }
        Check.Require(await Type("")==T(ClientKey.RenameEmpty) && await Type(" ")==T(ClientKey.RenameEmpty) && await Type("a/b")==T(ClientKey.RenameSlash) && await Type("hit")=="" && s.Sent.Count==0,"A name was not checked before it was sent");
        Check.Require(await Type("Hit")=="","A change of case is a change"); await Says(s,Totals(ClientKey.Rename,1,0,0,0));
        Check.Require(s.Sent[0] is ItemStat { Path:"In" } && s.Sent[1] is ItemMove { Copy:null,Moves:[{ Name:"Hit" } one] } && one.From==new LiveItem("In/hit","id:hit","revhit") && one.ToParent==new LiveItem("In","id:In"),"The hit was not renamed in its own folder");
    }

    /// <summary>When the destination cannot be found, nothing is sent and every item failed with the reason; Cancel during the lookup cancels every item.</summary>
    private static async Task LostDestination(Screen s)
    {
        s.Answer=Lists(_=>[Item("a"),Item("b")]); ApiResult found=null!; TaskCompletionSource<ApiResult> held=null!;
        s.Act=(input,_,_)=>input is ItemStat ? held?.Task ?? (found==null ? throw new IOException("raw") : Task.FromResult(found)) : throw new InvalidDataException("An action was sent without its destination");
        await s.Open(First); await s.Shows("a|b","");
        async Task Renamed(string totals,string reason,Action? between=null)
        {
            await Named(s,"a","new"); between?.Invoke();
            await Says(s,totals); var sheet=await Sheet(s,()=>Jobs(s).GetChildAt(0)!.PerformClick());
            s.Do(()=>Check.Require(UiWait.Tree(sheet).OfType<TextView>().Any(v=>v.Text==ClientText.Format(ClientKey.FilesProblem,"a",reason)),"The reason is missing: "+reason)); Press(s,sheet,ClientKey.FilesDismiss); await Says(s);
        }
        var looked=UpdateCheckTests.Results(nameof(ItemStat)); var moves=UpdateCheckTests.Results(ScreenHost.Method(nameof(ItemMove)));
        int Refused()=>moves().Count(r=>r.StartsWith(ApiResult.NotReady+"|"));
        foreach(var reply in new ApiResult[]{null!,new(ApiResult.Absent),new(ApiResult.Absent,Reason:"raw host text"),Screen.Failure(ApiResult.Failed),new(ApiResult.Ok,new ItemMetadata("","id:file","r",false,1,1,null)),new(ApiResult.Ok,new ItemMetadata("","",null,true,null,null,null))}) {
            found=reply; await Renamed(Totals(ClientKey.Rename,0,1,0,0),global::SyncShark.Core.Contracts.Text.Get(TextKey.FilesDestinationUnbound));
        }
        Check.Require(looked().Length==2,"A failed lookup and the host's text for one are not in the log");
        Check.Require(Refused()==6,"An action that was not sent is not in the log once: "+Refused());
        held=new(); s.Closing=()=>held.TrySetCanceled();
        await Renamed(Totals(ClientKey.Rename,0,0,0,1),ApiResult.Cancelled,()=>{ s.Do(()=>{ FilesJobs.All[0].Job.Cancel(); Check.Require(s.Token.IsCancellationRequested,"Cancel did not reach the lookup"); held.SetResult(new(ApiResult.Unknown)); }); });
        Check.Require(Refused()==6,"A cancelled action is in the log as refused");
    }

    /// <summary>A refused rename and a refused move say why, in the sentence of the reason; the technical text behind a sentence is in the app's log only. A reply with the host's own sentence shows it as it stands; one whose reason is for the log gets the general sentence.</summary>
    private static async Task SaysWhy(Screen s)
    {
        const string raw="raw host text";
        static string Said(TextKey key)=>global::SyncShark.Core.Contracts.Text.Get(key,(TextArg.Path,"a"));
        s.Answer=Lists(path=>path=="" ? [Item("In",true),Item("a")] : []);
        await s.Open(First); await s.Shows("In|a","");
        foreach(var label in new[]{ClientKey.Rename,ClientKey.FilesMove}) foreach(var (outcome,reply,reason) in new (ItemOutcome,ApiResult,string)[]{
            (new("a",ApiResult.Failed,Said(TextKey.FailDropboxNoPermission)),new(ApiResult.Partial),Said(TextKey.FailDropboxNoPermission)),
            (null!,new(ApiResult.Failed,Reason:raw,Refusal:TextKey.FailLocalNoSpace),Said(TextKey.FailLocalNoSpace)),
            (null!,new(ApiResult.Partial,Reason:raw),Said(TextKey.RequestFailed)),(null!,new(ApiResult.Refused,Reason:raw),raw)}) {
            s.Act=async(input,output,_)=>{
                if(input is ItemStat) return new(ApiResult.Ok,new ItemMetadata("","id:top",null,true,null,null,null));
                if(outcome!=null) await output(outcome); return reply; };
            var results=UpdateCheckTests.Results(ScreenHost.Method(nameof(ItemMove)));
            if(label==ClientKey.Rename) await Named(s,"a","new");
            else { await Details(s,"a",label); await Closed(s); s.Tap("In"); await s.Shows("",T(ClientKey.FilesEmpty)); Press(s,Bar(s),ClientKey.FilesMoveHere); }
            await Says(s,Totals(label,0,outcome!=null ? 1 : 0,outcome!=null ? 0 : 1,0)); await s.Until(()=>FilesJobs.All[0].Job is { Running:false } && !s.Reading,"the end of the action");
            var sheet=await Job(s); var text=""; s.Do(()=>text=Texts(sheet));
            Check.Require(text.Contains(raw)==(reason==raw) && text.EndsWith(ClientText.Format(ClientKey.FilesProblem,"a",reason)),label+" does not say why: "+text);
            Check.Require(results().Count(r=>r.EndsWith("|"+raw))==(reply.Reason==null ? 0 : 1),label+": the host's text is not in the log once");
            Press(s,sheet,ClientKey.FilesDismiss); await Closed(s); await Says(s);
            if(label==ClientKey.FilesMove) { s.Back(true); await s.Shows("In|a",""); }
        }
    }

    /// <summary>Runs with a neutral clip, so that a link of an earlier case cannot pass for a copied one, and takes the clip of the case away again. The case can only ask whether the clip is a given text: what a clipboard holds can be private and never gets into a message.</summary>
    private static async Task Clipped(Screen s,Func<Func<string,bool>,Task> work)
    {
        var clipboard=(ClipboardManager)s.Main.GetSystemService(Context.ClipboardService)!; bool Holds(string text)=>clipboard.PrimaryClip?.GetItemAt(0)?.Text==text;
        s.Do(()=>clipboard.PrimaryClip=ClipData.NewPlainText("",nameof(Clipped)));
        try { await work(Holds); } finally { s.Do(()=>{ if(Holds(nameof(Clipped)) || Holds(Link)) clipboard.ClearPrimaryClip(); }); }
    }

    /// <summary>Only links that exist are copied; Retry sends only what failed, and what is unknown is never sent again.</summary>
    private static Task LinksAndRetry(Screen s)=>Clipped(s,async holds=>{
        s.Answer=Lists(_=>[Item("a"),Item("b"),Item("c")]);
        s.Act=async(_,output,_)=>{ await output(new("a",ApiResult.Ok,Value:Link)); await output(new("b",ApiResult.Failed,"denied")); return new(ApiResult.Partial); };
        await s.Open(First); await s.Shows("a|b|c",""); Hold(s,"a"); s.Tap("b"); s.Tap("c"); var copied=UpdateCheckTests.Results(nameof(ClientKey.Copy)); await s.Choose(ClientKey.FilesLink); await Says(s,Totals(ClientKey.FilesLink,1,1,1,0));
        s.Do(()=>Check.Require(holds(Link),"The clipboard does not hold the one link that exists")); Check.Require(copied() is [var copy] && copy.StartsWith(ApiResult.Ok+"|") && !copy.Contains("example.invalid"),"The copied link is not in the log once, or its address is: "+string.Join(", ",copied()));
        s.Act=Done; s.Sent.Clear(); Press(s,await Sheet(s,()=>Jobs(s).GetChildAt(0)!.PerformClick()),ClientKey.FilesRetryFailed); await Says(s,Totals(ClientKey.FilesLink,2,0,1,0));
        Check.Require(s.Sent[0] is ItemLink { Account:"account-one",Paths:["b"] },"Retry sent something else than the failed item");
        var sheet=await Sheet(s,()=>Jobs(s).GetChildAt(0)!.PerformClick()); s.Do(()=>Check.Require(Buttons(sheet.FindViewById(Resource.Id.sheet_actions)!)==T(ClientKey.FilesDismiss),"An unknown item can be sent again")); Press(s,sheet,ClientKey.FilesDismiss);
    });

    /// <summary>The account is gone by the time of Retry: the item fails in our own words, and the host's own text is in the app's log only.</summary>
    private static async Task GoneAccount(Screen s)
    {
        const string raw="The given key was not present in the dictionary.";
        s.Answer=Lists(_=>[Item("a")]); s.Act=Ends(new ItemOutcome("a",ApiResult.Failed,"denied"));
        await s.Open(First); await s.Shows("a",""); await Details(s,"a",ClientKey.FilesLink); await Closed(s); await Says(s,Totals(ClientKey.FilesLink,0,1,0,0));
        var results=UpdateCheckTests.Results(ScreenHost.Method(nameof(ItemLink))); s.Act=(_,_,_)=>Task.FromResult(new ApiResult(ApiResult.Absent,Reason:raw,Refusal:TextKey.RequestFailed)); s.Sent.Clear();
        Press(s,await Job(s),ClientKey.FilesRetryFailed); await s.Until(()=>s.Sent.Count==1 && FilesJobs.All[0].Job is { Running:false },"the end of the retry");
        var sheet=await Job(s); var text=""; s.Do(()=>text=Texts(sheet));
        Check.Require(!text.Contains(raw) && text.EndsWith(ClientText.Format(ClientKey.FilesProblem,"a",global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed))),text);
        Check.Require(results().Any(r=>r.EndsWith("|"+raw)),"The host's text is not in the log"); await Leave(s);
    }

    private static Task LinkElsewhere(Screen s)=>Clipped(s,_=>Elsewhere(s,ClientKey.FilesLink));
    private static Task DeleteElsewhere(Screen s)=>Elsewhere(s,ClientKey.FilesDelete);
    /// <summary>An action ends while another folder is open, which its feed follows: the end reads nothing, whether or not the action changed a folder, and ticks on rows beyond the first page stay.</summary>
    private static async Task Elsewhere(Screen s,ClientKey label)
    {
        s.Answer=async(input,page)=>{
            if(input is FolderChanges) await Task.Delay(Timeout.Infinite,s.Token); // The feed says nothing until the page stops it.
            if(input is not FolderChildren list) return Screen.Reply(input);
            if(list.Path=="B") { await page([Item("p1")]); await page([Item("p2")]); } else await page(list.Path=="" ? [Item("A",true),Item("B",true)] : [Item("a")]);
            return new(ApiResult.Ok,new FolderCursor("listed")); };
        var end=new TaskCompletionSource<ApiResult>(); Func<ItemOutcome,Task> tell=null!; s.Closing=()=>end.TrySetCanceled(); s.Act=(_,output,_)=>{ tell=output; return end.Task; };
        await s.Open(First); await s.Shows("A|B",""); s.Tap("A"); await s.Shows("a","");
        var sheet=await Sheet(s,()=>Row(s,"a").FindViewById(Resource.Id.activity_menu)!.PerformClick());
        if(label==ClientKey.FilesDelete) await Answer(s,()=>UiWait.Tree(sheet).OfType<Button>().Single(b=>b.Text==T(label)).PerformClick(),true); else { Press(s,sheet,label); await Closed(s); }
        s.Back(true); await s.Shows("A|B",""); s.Tap("B"); await s.Shows("p1|p2",""); await s.Until(()=>s.Sent[^1] is FolderChanges,"the feed of the open folder"); Hold(s,"p2"); s.Tap("p1"); s.Sent.Clear();
        await tell(new("A/a",ApiResult.Ok,Value:label==ClientKey.FilesLink ? Link : null)); end.SetResult(new(ApiResult.Ok)); await Says(s,Totals(label,1,0,0,0));
        UiWait.Rest(s.Runner); Marked(s,"p1|p2");
        s.Do(()=>Check.Require(s.Sent.Count==0 && s.Main.Title==ClientText.Format(ClientKey.FilesSelected,2),"The end of "+label+" read the folder again or took ticks away"));
        s.Back(true);
    }

    /// <summary>The feed of the open folder has ended without a word, so nothing brings what an action changes: its end reads the folder once. <see cref="DeleteElsewhere"/> has the feed that still runs. Notices a folder that keeps the deleted item.</summary>
    private static async Task FeedOver(Screen s)
    {
        bool deleted=false; var end=new TaskCompletionSource<ApiResult>(); Func<ItemOutcome,Task> tell=null!; s.Closing=()=>end.TrySetCanceled(); s.Act=(_,output,_)=>{ tell=output; return end.Task; };
        s.Answer=async(input,page)=>{
            if(input is not FolderChildren) return Screen.Reply(input); // To a request for changes this is the end: an answer without a cursor.
            await page(deleted ? [Item("b")] : [Item("a"),Item("b")]); return new(ApiResult.Ok,new FolderCursor("listed")); };
        await s.Open(First); await s.Shows("a|b",""); await s.Until(()=>s.Sent[^1] is FolderChanges,"the feed of the open folder"); UiWait.Rest(s.Runner);
        await Answer(s,()=>UiWait.Tree(Bar(s)).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesDelete)).PerformClick(),yes:true,first:()=>Hold(s,"a")); await Says(s,Totals(ClientKey.FilesDelete,0,0,0,0));
        s.Sent.Clear(); deleted=true; await tell(new("a",ApiResult.Ok)); end.SetResult(new(ApiResult.Ok));
        await s.Shows("b",""); await Says(s,Totals(ClientKey.FilesDelete,1,0,0,0)); UiWait.Rest(s.Runner);
        s.Do(()=>Check.Require(s.Sent is [FolderChildren,FolderChanges],"The folder was not read once: "+string.Join(", ",s.Sent.Select(i=>i.GetType().Name))));
    }

    /// <summary>Two actions run on while the phone is turned; each keeps its own totals and Cancel, and the end of one reads the place in view again, which no feed follows here.</summary>
    private static async Task TwoAtOnce(Screen s)
    {
        s.Answer=Lists(_=>[Item("a"),Item("b")]); var held=new List<(TaskCompletionSource<ApiResult> End,Func<ItemOutcome,Task> Output,CancellationToken Token)>();
        s.Act=(_,output,token)=>{ var end=new TaskCompletionSource<ApiResult>(); held.Add((end,output,token)); return end.Task; }; s.Closing=()=>{ foreach(var one in held) one.End.TrySetCanceled(); };
        await s.Open(First); await s.Shows("a|b","");
        foreach(var name in new[]{"a","b"}) await Answer(s,()=>UiWait.Tree(Bar(s)).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesDelete)).PerformClick(),yes:true,first:()=>Hold(s,name));
        await Says(s,Totals(ClientKey.FilesDelete,0,0,0,0),Totals(ClientKey.FilesDelete,0,0,0,0));
        s.Do(()=>{ s.Page.Stop(); s.Page=new(s.Main,null,s.Request); }); await s.Open(Second); await s.Shows("a|b",""); s.Sent.Clear();
        await held[1].Output(new("b",ApiResult.Failed,"denied")); held[1].End.SetResult(new(ApiResult.Partial)); await Says(s,Totals(ClientKey.FilesDelete,0,0,0,0),Totals(ClientKey.FilesDelete,0,1,0,0));
        UiWait.Rest(s.Runner); Check.Require(s.Sent is [FolderChildren { Account:"account-two" }] && !held[0].Token.IsCancellationRequested,"The place in view was not read once, or the first action was stopped");
        Press(s,await Sheet(s,()=>Jobs(s).GetChildAt(0)!.PerformClick()),ClientKey.Cancel); Check.Require(held[0].Token.IsCancellationRequested,"Cancel did not reach the action");
        // The page is out of view when the action ends; its result is there on return.
        s.Do(s.Page.Stop); await held[0].Output(new("a",ApiResult.Cancelled)); held[0].End.SetResult(new(ApiResult.Partial)); UiWait.Rest(s.Runner); Check.Require(s.Sent.Count==1,"A page out of view was read");
        s.Do(s.Page.Open); await Says(s,Totals(ClientKey.FilesDelete,0,0,0,1),Totals(ClientKey.FilesDelete,0,1,0,0));
    }

    /// <summary>Deleted items show only when asked for, are never found by a search, and offer to be restored; no version is chosen for the user. Notices a Show Deleted that another account or all accounts turn off, a Clear there that leaves it on, and a change of it that is not in the log once.</summary>
    private static async Task Deleted(Screen s)
    {
        var gone=new FolderChild("gone",false,Deleted:true);
        s.Answer=async(input,page)=>{ if(input is FolderChildren list) await page(list.IncludeDeleted==true ? [Item("live"),gone] : [Item("live")]); if(input is ItemSearch) await page([Item("live",false,"")]); return Screen.Reply(input); };
        s.Act=async(_,output,_)=>{ await output(new("gone",ApiResult.Failed,global::SyncShark.Core.Contracts.Text.Get(TextKey.FilesRestoreNoHistory))); return new(ApiResult.Partial); };
        var logged=FilesPageTests.Presses(); await s.Open(First); await s.Shows("live",""); await s.Choose(ClientKey.FilesShowDeleted); await s.Shows("gone|live","");
        s.Do(()=>Check.Require(Row(s,"gone").FindViewById<TextView>(Resource.Id.row_detail)!.Text==T(ClientKey.FilesDeleted),"The row does not say that it is deleted"));
        Check.Require(!(await Details(s,"live")).Contains(T(ClientKey.FilesRestore)) && await Details(s,"gone")==Labels(ClientKey.FilesRestore,ClientKey.FilesVersions,ClientKey.FilesDeletedWebsite),"Wrong offers");
        Hold(s,"gone"); s.Tap("live"); s.Do(()=>Check.Require(!Bar(s).IsShown,"Live and deleted items have an action in common")); s.Back(true);
        s.Submit("live"); await s.Shows("live",""); s.Back(true); await s.Shows("gone|live","");
        using var state=new global::Android.OS.Bundle(); s.Do(()=>{ s.Page.Stop(); state.PutAll(s.Page.Store()); s.Page=new(s.Main,state,s.Request); s.Page.Open(); }); await s.Shows("gone|live","");
        var sheet=await Sheet(s,()=>Row(s,"gone").FindViewById(Resource.Id.activity_menu)!.PerformClick()); s.Sent.Clear();
        var question=await Answer(s,()=>UiWait.Tree(sheet).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesRestore)).PerformClick(),true); Check.Require(question==ClientText.Format(ClientKey.FilesRestoreQuestion,"gone",First),question);
        await Says(s,Totals(ClientKey.FilesRestore,0,1,0,0)); Check.Require(s.Sent[0] is ItemRestore { Items:[{ Path:"gone",Rev:null }] },"A version was chosen");
        s.Sent.Clear(); await s.Choose(ClientKey.Clear); await s.Shows("live",""); Check.Require(s.Sent.Count==1,"Clear read "+s.Sent.Count+" times");
        var all=First+"|"+Second+"|Third account"; await s.Choose(ClientKey.FilesShowDeleted); await s.Shows("gone|live",""); s.Back(true); await s.Shows(all,"");
        s.Do(()=>Check.Require(s.Find<View>(Resource.Id.files_menu).ContentDescription==s.Main.GetString(Resource.String.filters_active),"All accounts do not say that a filter is on"));
        s.Tap(Second); await s.Shows("gone|live",""); s.Back(true); await s.Shows(all,""); await s.Choose(ClientKey.Clear); s.Tap(First); await s.Shows("live","");
        string chosen=FilesPageTests.Press(nameof(ClientKey.Account)),back=FilesPageTests.Press(nameof(ClientKey.FilesBack)); string Shown(bool on)=>FilesPageTests.Press(nameof(ClientKey.FilesShowDeleted),on.ToString());
        Check.Require(logged().SequenceEqual([chosen,Shown(true),Shown(false),Shown(true),back,chosen,back,Shown(false),chosen]),"The presses in the log: "+string.Join(", ",logged()));
    }

    /// <summary>Several deleted items at once: each has its own end, and every reason is shown.</summary>
    private static async Task Restores(Screen s)
    {
        string live=global::SyncShark.Core.Contracts.Text.Get(TextKey.FilesRestoreLive),none=global::SyncShark.Core.Contracts.Text.Get(TextKey.FilesRestoreNoHistory);
        s.Answer=async(input,page)=>{ if(input is FolderChildren { IncludeDeleted:true }) await page([..new[]{"back","denied","empty","live"}.Select(n=>new FolderChild(n,false,Deleted:true))]); return Screen.Reply(input); };
        s.Act=Ends(new("back",ApiResult.Ok),new("denied",ApiResult.Failed,"No permission"),new("empty",ApiResult.Failed,none),new("live",ApiResult.Failed,live));
        await s.Open(First); await s.Shows("",T(ClientKey.FilesEmpty)); await s.Choose(ClientKey.FilesShowDeleted); await s.Shows("back|denied|empty|live","");
        Hold(s,"back"); foreach(var name in new[]{"denied","empty","live"}) s.Tap(name); s.Sent.Clear();
        var question=await Answer(s,()=>{},true,pick:ClientKey.FilesRestore); Check.Require(question==ClientText.Format(ClientKey.FilesRestoreQuestion,4,First),question);
        await Says(s,Totals(ClientKey.FilesRestore,1,3,0,0)); Check.Require(s.Sent[0] is ItemRestore { Items.Length:4 } sent && sent.Items.All(i=>i.Rev==null),"Not every item was sent, or a version was chosen");
        var sheet=await Job(s); var text=""; s.Do(()=>text=Texts(sheet));
        Check.Require(text.EndsWith(string.Join(System.Environment.NewLine,new[]{("denied","No permission"),("empty",none),("live",live)}.Select(p=>ClientText.Format(ClientKey.FilesProblem,p.Item1,p.Item2)))),text); await Leave(s);
    }

    /// <summary>A tick belongs to what the row shows now: as soon as another item has the path, or none, it is gone, also while the rest of the folder is still being read and when it never comes.</summary>
    private static async Task LatePage(Screen s)
    {
        var deleted=new List<string>(); s.Act=Done;
        foreach(var end in new[]{ApiResult.Ok,ApiResult.Partial}) {
            s.Answer=Lists(_=>[Item("a"),Item("gone"),Item("same")]); s.Do(s.Page.Open);
            if(end==ApiResult.Ok) { await s.Shows(First+"|"+Second+"|Third account",""); s.Tap(First); }
            await s.Shows("a|gone|same",""); Hold(s,"a"); s.Tap("gone"); s.Tap("same");
            var rest=new TaskCompletionSource<ApiResult>(); s.Closing=()=>rest.TrySetCanceled();
            s.Answer=async(_,page)=>{ await page([Item("a") with { Id="id:other" },Item("same")]); return await rest.Task; };
            s.Do(()=>{ s.Page.Stop(); s.Page.Open(); }); await s.Until(()=>s.Reading && s.Names=="a|same" && !s.List.IsLayoutRequested,"first page while the rest is read"); Marked(s,"same");
            s.Do(()=>Check.Require(s.Main.Title==ClientText.Format(ClientKey.FilesSelected,1),"A tick stayed on another item, or on none: "+s.Main.Title));
            await Answer(s,()=>UiWait.Tree(Bar(s)).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesDelete)).PerformClick(),false);
            s.Do(()=>rest.SetResult(end==ApiResult.Ok ? Screen.Reply(null) : Screen.Failure(end))); await s.Until(()=>!s.Reading && !s.List.IsLayoutRequested,"end of the read"); Marked(s,"same");
            s.Do(()=>Check.Require(s.Main.Title==ClientText.Format(ClientKey.FilesSelected,1),"The end of the read changed the ticks")); s.Sent.Clear(); deleted.Add(Totals(ClientKey.FilesDelete,1,0,0,0));
            await Answer(s,()=>UiWait.Tree(Bar(s)).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesDelete)).PerformClick(),true); await Says(s,[..deleted]);
            Check.Require(s.Sent[0] is ItemDelete { Items:[var one] } && one==new LiveItem("same","id:same","revsame"),"Another item was sent than the one that kept its tick");
        }
    }

    /// <summary>A long press between a new list and its layout means the item that the pressed row still shows. The new list ticks and sends it as it has it now, wherever it stands; an item that was replaced or has left ticks nothing, and never what has its path now.</summary>
    private static async Task HeldRow(Screen s)
    {
        FolderChild b=Item("b"),c=Item("c"),d=Item("d"); s.Answer=Lists(_=>[b,c,d]); s.Act=Done; await s.Open(First); await s.Shows("b|c|d","");
        foreach(var (next,ticks) in new (FolderChild[],bool)[]{([Item("a"),b,c with { Rev="revlater" },d],true),([b,c with { Id="id:other" },d],false),([b],false)}) {
            s.Answer=Lists(_=>[b,c,d]); await s.Choose(ClientKey.Refresh); await s.Shows("b|c|d","");
            var names=string.Join("|",next.Select(item=>item.Name)); bool early=false;
            s.Do(()=>{
                var row=Row(s,"c"); s.Table.RegisterDataSetObserver(new BeforeLayout(s.Table,()=>{
                    early=s.List.IsLayoutRequested && s.Names==names && row.FindViewById<TextView>(Resource.Id.row_title)!.Text=="c"; row.PerformLongClick(); }));
            });
            s.Answer=Lists(_=>next); await s.Choose(ClientKey.Refresh); await s.Shows(names,"");
            Check.Require(early,"The row was already bound again"); Marked(s,ticks ? "c" : "");
            s.Do(()=>Check.Require(s.Main.Title==(ticks ? ClientText.Format(ClientKey.FilesSelected,1) : T(ClientKey.FilesTab)),"The long press ticked the wrong number of items: "+s.Main.Title));
            if(!ticks) continue;
            s.Sent.Clear(); await Answer(s,()=>UiWait.Tree(Bar(s)).OfType<Button>().Single(button=>button.Text==T(ClientKey.FilesDelete)).PerformClick(),true); await s.Until(()=>!s.Reading && s.Sent.Any(sent=>sent is FolderChildren),"the read after the delete");
            Check.Require(s.Sent[0] is ItemDelete { Items:[var one] } && one==new LiveItem("c","id:c","revlater"),"Another item was sent than the one the pressed row showed");
        }
    }
    /// <summary>Acts once after the page has taken a new list, before that list is laid out: a message at the front of the queue comes before the next frame.</summary>
    private sealed class BeforeLayout(FilesRows table,Action act) : global::Android.Database.DataSetObserver
    {
        public override void OnChanged() { table.UnregisterDataSetObserver(this); new global::Android.OS.Handler(global::Android.OS.Looper.MainLooper!).PostAtFrontOfQueue(act); }
    }

    /// <summary>Retry of a delete asks again, from any page: how many items it sends and in which account. No sends nothing.</summary>
    private static async Task DeleteAgain(Screen s)
    {
        s.Answer=Lists(_=>[Item("a"),Item("b",true),Item("c")]); s.Act=Ends(new("a",ApiResult.Ok),new("b",ApiResult.Failed,"denied"),new("c",ApiResult.Failed,"denied"));
        await s.Open(First); await s.Shows("b|a|c",""); Hold(s,"a"); s.Tap("b"); s.Tap("c");
        await Answer(s,()=>UiWait.Tree(Bar(s)).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesDelete)).PerformClick(),true); await Says(s,Totals(ClientKey.FilesDelete,1,2,0,0));
        s.Back(true); await s.Shows(First+"|"+Second+"|Third account",""); s.Tap(Second); await s.Shows("b|a|c",""); s.Act=Done;
        foreach(var yes in new[]{false,true}) {
            s.Sent.Clear(); var sheet=await Job(s); var question=await Answer(s,()=>UiWait.Tree(sheet).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesRetryFailed)).PerformClick(),yes);
            Check.Require(question==ClientText.Format(ClientKey.FilesDeleteQuestion,2,First),question);
            if(!yes) { UiWait.Rest(s.Runner); Check.Require(s.Sent.Count==0,"No is not no"); }
        }
        await Says(s,Totals(ClientKey.FilesDelete,3,0,0,0));
        Check.Require(s.Sent.OfType<ItemDelete>().Select(d=>(d.Account,d.Items.Single())).SequenceEqual([("account-one",new LiveItem("b","id:b")),("account-one",new LiveItem("c","id:c","revc"))]),"Retry sent other items");
    }

    /// <summary>Retry of a restore asks the question of the first time again: how many items it sends, or which one, and in which account. No sends nothing.</summary>
    private static async Task RestoreAgain(Screen s)
    {
        s.Answer=async(input,page)=>{ if(input is FolderChildren { IncludeDeleted:true }) await page([..new[]{"a","b","c"}.Select(n=>new FolderChild(n,false,Deleted:true))]); return Screen.Reply(input); };
        s.Act=Ends(new("a",ApiResult.Ok),new("b",ApiResult.Failed,"denied"),new("c",ApiResult.Failed,"denied"));
        await s.Open(First); await s.Shows("",T(ClientKey.FilesEmpty)); await s.Choose(ClientKey.FilesShowDeleted); await s.Shows("a|b|c",""); Hold(s,"a"); s.Tap("b"); s.Tap("c");
        await Answer(s,()=>{},true,pick:ClientKey.FilesRestore); await Says(s,Totals(ClientKey.FilesRestore,1,2,0,0));
        s.Act=Ends(new("b",ApiResult.Ok),new("c",ApiResult.Failed,"denied"));
        foreach(var (what,yes) in new (object,bool)[]{(2,false),(2,true),("c",false)}) {
            s.Sent.Clear(); var sheet=await Job(s); var question=await Answer(s,()=>UiWait.Tree(sheet).OfType<Button>().Single(b=>b.Text==T(ClientKey.FilesRetryFailed)).PerformClick(),yes);
            Check.Require(question==ClientText.Format(ClientKey.FilesRestoreQuestion,what,First),question);
            if(yes) { await Says(s,Totals(ClientKey.FilesRestore,2,1,0,0)); Check.Require(s.Sent.OfType<ItemRestore>().Select(r=>r.Items.Single().Path).SequenceEqual(["b","c"]),"Retry sent other items"); }
            else { UiWait.Rest(s.Runner); Check.Require(s.Sent.Count==0,"No is not no"); }
        }
    }

    /// <summary>The destination is looked up once. When the move then fails, Retry goes to the same folder, whatever has its path by then.</summary>
    private static async Task SameDestinationAgain(Screen s)
    {
        s.Answer=async(input,page)=>{ if(input is FolderChildren) await page([Item("In",true)]); if(input is ItemSearch) await page([Item("hit",false,"In")]); return Screen.Reply(input); }; int looks=0;
        var fails=Ends(new ItemOutcome("In/hit",ApiResult.Failed,"busy"));
        s.Act=(input,output,stop)=>input is ItemStat ? Task.FromResult(new ApiResult(ApiResult.Ok,new ItemMetadata("In","id:look"+ ++looks,null,true,null,null,null))) : fails(input,output,stop);
        await s.Open(First); await s.Shows("In",""); s.Submit("hit"); await s.Shows("hit",""); await Named(s,"hit","new");
        await Says(s,Totals(ClientKey.Rename,0,1,0,0)); s.Sent.Clear(); Press(s,await Job(s),ClientKey.FilesRetryFailed); await s.Until(()=>s.Sent.Count==2 && !s.Reading,"sent again");
        Check.Require(looks==1 && s.Sent[0] is ItemMove { Moves:[{ ToParent.Id:"id:look1" }] },"Retry looked for the destination again");
    }

    /// <summary>One result repaints one row: the work grows with the results, not with the actions that are listed, also when the host refuses all items at once.</summary>
    private static async Task Repaints(Screen s)
    {
        FolderChild[] rows=[..Enumerable.Range(0,20).Select(i=>Item(i.ToString("D2")))]; s.Answer=Lists(_=>rows); s.Act=Done; await s.Open(First); await s.Until(()=>!s.Reading && s.Table.Count==20,"list");
        foreach(var others in new[]{1,6}) foreach(var count in new[]{10,20}) foreach(var refused in new[]{false,true}) {
            var held=new TaskCompletionSource(); s.Closing=()=>held.TrySetCanceled(); int own=0,other=0; View[] panel=[]; View[] Panel()=>[..Enumerable.Range(0,Jobs(s).ChildCount).Select(i=>Jobs(s).GetChildAt(i)!)];
            s.Do(()=>{ FilesJobs.All.Clear(); for(int i=0;i<others;i++) FilesJobs.Start(ClientKey.FilesLink,"other","Other",new ItemLink("other",["x"]),s.Request); s.Page.Stop(); });
            await s.Until(()=>FilesJobs.All.All(job=>job.Job is { Running:false }),"earlier actions");
            s.Act=async(input,output,stop)=>{ await held.Task; return refused ? new(ApiResult.NotReady,Reason:"no") : await Done(input,output,stop); };
            s.Do(()=>{
                FilesJobs.Start(ClientKey.FilesLink,"other","Other",new ItemLink("other",[..rows[..count].Select(r=>r.Name)]),s.Request); s.Page.Open(); var last=FilesJobs.All[^1];
                foreach(var job in FilesJobs.All) { var shown=job.Shown!; job.Shown=text=>{ if(job==last) own++; else other++; shown(text); }; }
                panel=Panel(); held.SetResult();
            });
            await s.Until(()=>FilesJobs.All[^1].Totals==Totals(ClientKey.FilesLink,refused ? 0 : count,refused ? count : 0,0,0) && FilesJobs.All[^1].Job is not { Running:true },"results"); s.Act=Done;
            s.Do(()=>Check.Require(own==count+1 && other==0,$"{count} results with {others} other actions: {own} own and {other} other repaints"));
            s.Do(()=>Check.Require(panel.Length==others+1 && Panel().SequenceEqual(panel),"The rows of the actions were made again"));
        }
    }

    /// <summary>However many actions are listed, the pinned head keeps its size and the list stays in view; the actions follow the rows.</summary>
    private static async Task ManyJobs(Screen s)
    {
        s.Answer=Lists(_=>[Item("a")]); s.Act=Done;
        s.Do(()=>{ for(int i=0;i<40;i++) FilesJobs.Start(ClientKey.FilesLink,"other","Other",new ItemLink("other",["x"]),s.Request); });
        await s.Until(()=>FilesJobs.All.All(job=>job.Job is { Running:false }),"listed actions");
        await s.Open(First); await s.Shows("a","");
        s.Do(()=>Check.Require(Jobs(s).ChildCount==40 && Screen.Visible(s.Path) && Screen.Visible(Row(s,"a")),"The actions pushed the list out of view"));
    }

    /// <summary>The sheet of a running action turns into the sheet of the finished one.</summary>
    private static async Task OpenSheet(Screen s)
    {
        s.Answer=Lists(_=>[Item("a")]); var end=new TaskCompletionSource<ApiResult>(); Func<ItemOutcome,Task> tell=null!; s.Closing=()=>end.TrySetCanceled(); s.Act=(_,output,_)=>{ tell=output; return end.Task; };
        await s.Open(First); await s.Shows("a",""); await Details(s,"a",ClientKey.FilesLink); await Closed(s); var sheet=await Job(s); s.Do(()=>Check.Require(Offers(sheet)==T(ClientKey.Cancel),"A running action offers "+Offers(sheet)));
        await tell(new("a",ApiResult.Failed,"denied")); end.SetResult(new(ApiResult.Partial));
        await s.Until(()=>WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.FindViewById(Resource.Id.sheet_actions)?.IsShown==true) is {} now && Offers(now)==Labels(ClientKey.FilesRetryFailed,ClientKey.FilesDismiss) &&
            Texts(now)==string.Join("|",Totals(ClientKey.FilesLink,0,1,0,0),First,ClientText.Format(ClientKey.FilesProblem,"a","denied")),"the sheet of the finished action");
        await Leave(s);
    }

    /// <summary>Android refuses a clip of several megabytes. The failed copy is logged and said above the page; while the page is away it is said when the page is back. The item whose link was not taken has failed like the other one: both are shown and can be sent again.</summary>
    private static async Task ClipFault(Screen s)
    {
        s.Answer=Lists(_=>[Item("a"),Item("b")]); s.Act=Ends(new("a",ApiResult.Ok,Value:new string('x',4*1024*1024)),new("b",ApiResult.Failed,"denied"));
        await s.Open(First); await s.Shows("a|b",""); Hold(s,"a"); s.Tap("b"); var results=UpdateCheckTests.Results(nameof(ClientKey.Copy)); await s.Choose(ClientKey.FilesLink); await Says(s,Totals(ClientKey.FilesLink,0,2,0,0));
        Check.Require(results().Length==1,"The failed copy is not in the log");
        s.Do(()=>Check.Require(s.Banner==s.Main.GetString(Resource.String.request_not_completed),"The failed copy is not said: "+s.Banner));
        var sheet=await Job(s); s.Do(()=>Check.Require(Texts(sheet).EndsWith(First+"|"+ClientText.Format(ClientKey.FilesProblem,"b","denied")+System.Environment.NewLine+ClientText.Format(ClientKey.FilesProblem,"a",s.Main.GetString(Resource.String.request_not_completed))) && Offers(sheet)==Labels(ClientKey.FilesRetryFailed,ClientKey.FilesDismiss),"A failed item is hidden: "+Texts(sheet))); await Leave(s);
        s.Do(()=>{ s.Main.Message(null); s.Page.Stop(); FilesJobs.Start(ClientKey.FilesLink,"other","Other",new ItemLink("other",["a","b"]),s.Request); });
        await s.Until(()=>FilesJobs.All[^1].Job is { Running:false },"the action without its page"); Check.Require(results().Length==2,"The failed copy without the page is not in the log");
        s.Do(()=>Check.Require(s.Banner=="" && FilesJobs.All[^1].Totals==Totals(ClientKey.FilesLink,0,2,0,0),"The action without its page: "+s.Banner));
        s.Do(s.Page.Open); await s.Until(()=>s.Banner==string.Format(s.Main.GetString(Resource.String.pair_action),T(ClientKey.FilesLink),s.Main.GetString(Resource.String.request_not_completed)),"the failed copy said with its name on return");
    }

    /// <summary>Runs with the page of the case as the one that Main has, which gets the answers of the windows.</summary>
    internal static async Task Hosted(Screen s,Func<Task> work)
    {
        FilesPage original=null!; s.Do(()=>{ original=s.Main.files; s.Main.files=s.Page; });
        try { await work(); } finally { s.Do(()=>s.Main.files=original); }
    }
    /// <summary>Android's window for files or a folder answers at once with this; null closes it.</summary>
    private static async Task Window(Screen s,string window,string? type,Intent? data,Func<Task> open)
    {
        using var filter=new IntentFilter(window); if(type!=null) filter.AddDataType(type);
        var monitor=s.Runner.AddMonitor(filter,new Instrumentation.ActivityResult(data==null ? Result.Canceled : Result.Ok,data),true)!;
        try { await open(); await s.Until(()=>monitor.Hits==1,"Android's window"); UiWait.Rest(s.Runner); } finally { s.Runner.RemoveMonitor(monitor); }
    }
    private static Intent Tree(string folder)
    {
        var data=new Intent(); data.SetData(global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,FolderAccess.PrimaryVolume+Path.GetRelativePath(FolderAccess.SharedRoot,folder))); return data;
    }
    /// <summary>The question that offers Android's window and the app's own page.</summary>
    private static async Task<View> Question(Screen s)
    {
        View box=null!; await s.Until(()=>(box=WindowInspector.GlobalWindowViews.LastOrDefault(v=>UiWait.Tree(v).OfType<Button>().Any(b=>b.IsShown && b.Text==T(ClientKey.ChooseFolder)))!)!=null,"the two places for a folder"); return box;
    }
    private static async Task PickFolder(Screen s,string folder,Func<Task> ask)
    {
        using var data=Tree(folder); await Window(s,Intent.ActionOpenDocumentTree,null,data,async()=>{ await ask(); Press(s,await Question(s),ClientKey.ChooseFolder); });
    }

    /// <summary>Ticked files and folders are downloaded into the folder that is picked. Notices a download that starts without a folder, ticks that a closed question takes away, a page for a folder that loses its title when the app comes back, a wrong request, and a folder in Dropbox that is read again although nothing changed there.</summary>
    private static Task Downloads(Screen s)=>Hosted(s,async()=>{
        using var disk=new TestStorage(new SharedStorage(s.Runner.TargetContext!)); var root=new Java.IO.File(disk.Root).CanonicalPath; var two=ClientText.Format(ClientKey.FilesSelected,2);
        s.Answer=Lists(_=>[Item("a"),Item("b",true)]); s.Act=Done; await s.Open(First); await s.Shows("b|a",""); Hold(s,"a"); s.Tap("b"); s.Sent.Clear();
        await s.Choose(ClientKey.FilesDownload); Press(s,await Question(s),ClientKey.Cancel); await Closed(s); UiWait.Rest(s.Runner);
        s.Do(()=>Check.Require(s.Sent.Count==0 && s.Main.Title==two,"A closed question started a download or took the ticks away"));
        await s.Choose(ClientKey.FilesDownload); var box=await Question(s); s.Do(()=>Check.Require(UiWait.Tree(box).OfType<Button>().Single(b=>b.Text==s.Main.GetString(Resource.String.picker_storage)).PerformClick(),"the app's own page"));
        await s.Until(()=>s.Main.Page.FindViewById(Resource.Id.folder_children)!=null && s.Main.Title==T(ClientKey.FilesDownload),"page for a folder of the phone");
        s.Do(()=>{ s.Page.Stop(); s.Page.Resume(); }); UiWait.Rest(s.Runner); s.Do(()=>Check.Require(s.Main.Title==T(ClientKey.FilesDownload),"The page below changed the title: "+s.Main.Title));
        s.Do(()=>ScreensTests.ClickDialog(Resource.Id.folder_cancel)); await s.Until(()=>s.Main.Page.FindViewById(Resource.Id.files_list)!=null && s.Main.Title==two,"Files with its ticks"); await s.Shows("b|a","");
        Check.Require(!s.Sent.OfType<ItemDownload>().Any(),"A cancelled page started a download"); s.Sent.Clear();
        await PickFolder(s,root,()=>s.Choose(ClientKey.FilesDownload)); await Says(s,Totals(ClientKey.FilesDownload,2,0,0,0)); UiWait.Rest(s.Runner);
        // The page read the folder again when it came back, and the ticks then have the order of the rows.
        Check.Require(s.Sent is [ItemDownload { Account:"account-one" } sent] && sent.Target==root && sent.Items.SequenceEqual([new VersionItem("b"),new VersionItem("a")]),
            "Wrong download, or the folder was read again: "+string.Join(" / ",s.Sent.Select(input=>input is ItemDownload wrong ? wrong.Target+" "+string.Join("|",wrong.Items.Select(item=>item.Path)) : input.GetType().Name)));
        s.Do(()=>Check.Require(s.Main.Title==T(ClientKey.FilesTab),"The selection stayed"));
    });

    /// <summary>Picked files and a picked folder go into the folder on screen. Notices uploads offered where they have no folder, a file that gets another name or place, one without a usable name, also with a backslash or the mark of a name that Dropbox could not give, that stops the others or is not said, an address that the user reads, and a Retry that sends something else.</summary>
    private static Task Uploads(Screen s)=>Hosted(s,async()=>{
        using var disk=new TestStorage(new SharedStorage(s.Runner.TargetContext!)); var folder=Directory.CreateDirectory(Path.Combine(new Java.IO.File(disk.Root).CanonicalPath,"Picked")).FullName;
        s.Answer=async(input,page)=>{ if(input is FolderChildren { Path:"" }) await page([Item("In",true)]); if(input is ItemSearch) await page([Item("hit",false,"In")]); return Screen.Reply(input); };
        async Task Offers(bool uploads,string where) { var menu=await FilesPageTests.Offered(s); Check.Require(new[]{ClientKey.FilesUpload,ClientKey.FilesUploadFolder}.All(key=>menu.Contains(T(key))==uploads),"Uploads in "+where+": "+string.Join("|",menu)); }
        await s.Open(); await Offers(false,"all accounts"); s.Tap(First); await s.Shows("In",""); s.Submit("hit"); await s.Shows("hit",""); await Offers(false,"a search");
        s.Back(true); await s.Shows("In",""); s.Tap("In"); await s.Shows("",T(ClientKey.FilesEmpty)); await Offers(true,"a folder"); s.Sent.Clear();
        string Served(string name)=>SelectedDocuments.Serve(new(name,null,null,()=>throw new InvalidOperationException("The page read a file"))); string first=Served("First.txt"),bad=Served("other/Bad.txt"),backslash=Served("bad\\name.txt"),respelled=Served(RelativePaths.StoredPath("bad\\name.txt")),second=Served("Second.txt");
        await Window(s,Intent.ActionOpenDocument,"*/*",null,()=>s.Choose(ClientKey.FilesUpload)); Check.Require(s.Sent.Count==0,"A closed window started an upload");
        s.Act=async(input,output,_)=>{ foreach(var item in ((ItemUpload)input).Items) await output(item.Source==second ? new(item.Source,ApiResult.Failed,"denied",Destination:item.To) : new(item.Source,ApiResult.Ok,Destination:item.To)); return new(ApiResult.Partial); };
        using var several=new Intent(); var clip=ClipData.NewRawUri("",global::Android.Net.Uri.Parse(first))!; foreach(var more in new[]{bad,backslash,respelled,second}) clip.AddItem(new ClipData.Item(global::Android.Net.Uri.Parse(more))); several.ClipData=clip;
        await Window(s,Intent.ActionOpenDocument,"*/*",several,()=>s.Choose(ClientKey.FilesUpload)); await Says(s,Totals(ClientKey.FilesUpload,1,1,0,0));
        await s.Until(()=>s.Banner==string.Join(System.Environment.NewLine,new[]{TextKey.UnsafePathSegment,TextKey.InvalidInventoryPath,TextKey.FailNameForbidden}.Select(key=>global::SyncShark.Core.Contracts.Text.Get(key))),"why three files were left out"); await s.Until(()=>FilesJobs.All[0].Job is { Running:false } && !s.Reading,"the read after the upload");
        Check.Require(s.Sent[0] is ItemUpload { Account:"account-one" } sent && sent.Items.SequenceEqual([new UploadEntry(first,"In/First.txt"),new UploadEntry(second,"In/Second.txt")]) && s.Sent.OfType<FolderChildren>().Count()==1,"Wrong upload, or the folder was not read once afterwards");
        var sheet=await Job(s); s.Do(()=>Check.Require(Texts(sheet).EndsWith("|"+ClientText.Format(ClientKey.FilesProblem,"Second.txt","denied")),"The failed file is not named: "+Texts(sheet)));
        s.Act=Done; s.Sent.Clear(); Press(s,sheet,ClientKey.FilesRetryFailed); await Says(s,Totals(ClientKey.FilesUpload,2,0,0,0)); Check.Require(s.Sent[0] is ItemUpload { Items:[var again] } && again==new UploadEntry(second,"In/Second.txt"),"Retry sent something else");
        await s.Until(()=>FilesJobs.All[0].Job is { Running:false } && !s.Reading,"the read after the retry"); s.Sent.Clear();
        await PickFolder(s,folder,()=>s.Choose(ClientKey.FilesUploadFolder)); await Says(s,Totals(ClientKey.FilesUpload,2,0,0,0),Totals(ClientKey.FilesUploadFolder,1,0,0,0));
        Check.Require(s.Sent[0] is ItemUpload { Items:[var whole] } && whole==new UploadEntry(folder,"In/Picked"),"The folder went elsewhere"); s.Do(()=>Check.Require(s.Banner=="","An old message stayed"));
    });

    /// <summary>The app that has the picked file tells its name only after the user has gone to another folder. Notices an upload that then takes away the ticks or the message there, and one that follows the user.</summary>
    private static Task LateUpload(Screen s)=>Hosted(s,async()=>{
        const string there="message of the other folder",name="Held.txt"; var asked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var told=new TaskCompletionSource(); s.Closing=()=>told.TrySetResult(); bool released=false;
        var address=SelectedDocuments.Serve(new(name,null,null,()=>throw new InvalidOperationException("The page read a file"),_=>{ asked.TrySetResult(); released=told.Task.Wait(Check.HangLimit); }));
        s.Answer=Lists(path=>path=="" ? [Item("B",true)] : [Item("x"),Item("y")]); s.Act=Done; await s.Open(First); await s.Shows("B","");
        using var held=new Intent(); held.SetData(global::Android.Net.Uri.Parse(address)); await Window(s,Intent.ActionOpenDocument,"*/*",held,()=>s.Choose(ClientKey.FilesUpload));
        await StageLimit.Run("the name is asked for",token=>asked.Task.WaitAsync(token));
        s.Tap("B"); await s.Shows("x|y",""); Hold(s,"x"); s.Do(()=>{ s.Main.Message(there); s.Sent.Clear(); });
        told.TrySetResult(); await Says(s,Totals(ClientKey.FilesUpload,1,0,0,0)); Check.Require(released,"The app told the name before the case let it"); await s.Until(()=>FilesJobs.All[0].Job is { Running:false } && !s.Reading,"the read after the upload");
        Marked(s,"x"); s.Do(()=>Check.Require(s.Banner==there,"The upload took the message of another folder away: "+s.Banner));
        Check.Require(s.Sent[0] is ItemUpload { Items:[var one] } && one==new UploadEntry(address,name),"The file went elsewhere"); s.Back(true);
    });

    /// <summary>The versions of one file. Notices a version that is left out or in another order, a Download or Restore of another version, a restore without a question, a refusal without its reason, a read that goes on after the sheet is closed, and an end that is not in the log.</summary>
    private static Task Versions(Screen s)=>Hosted(s,async()=>{
        using var disk=new TestStorage(new SharedStorage(s.Runner.TargetContext!)); var root=new Java.IO.File(disk.Root).CanonicalPath; RevisionEntry[] kept=[new("newer",1_700_000_000,2000),new("older",1_600_000_000,1000)];
        Func<Task<ApiResult>> versions=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new RevisionList(false,kept,true))); s.Act=Done;
        s.Answer=async(input,page)=>{ if(input is ItemRevisions) return await versions(); if(input is FolderChildren) await page([Item("a")]); return Screen.Reply(input); };
        await s.Open(First); await s.Shows("a",""); var logged=UpdateCheckTests.Results(nameof(ItemRevisions));
        string Line(RevisionEntry version)=>string.Join("|",ClientText.Format(ClientKey.FilesVersion,DateTimeOffset.FromUnixTimeSeconds(version.Modified).LocalDateTime,ClientText.FormatSize((ulong)version.Size),version.Rev),T(ClientKey.FilesDownload),T(ClientKey.FilesRestore));
        async Task<View> Listed(string text)
        {
            await Details(s,"a",ClientKey.FilesVersions); View sheet=null!;
            await s.Until(()=>(sheet=WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.FindViewById(Resource.Id.sheet_body)?.IsShown==true && Texts(v)==text)!)!=null,"versions: "+text); return sheet;
        }
        void Take(View sheet,ClientKey label,int version)=>s.Do(()=>Check.Require(UiWait.Tree(sheet).OfType<Button>().Where(b=>b.Text==T(label)).ElementAt(version).PerformClick(),label+" of version "+version));
        var all=string.Join("|","a",Line(kept[0]),Line(kept[1]),T(ClientKey.FilesMoreVersions)); var shown=await Listed(all);
        Check.Require(s.Sent[^1] is ItemRevisions { Account:"account-one",Path:"a" },"The versions of another file were read"); s.Sent.Clear();
        await PickFolder(s,root,()=>{ Take(shown,ClientKey.FilesDownload,0); return Task.CompletedTask; }); await Says(s,Totals(ClientKey.FilesDownload,1,0,0,0));
        Check.Require(s.Sent[0] is ItemDownload { Items:[var one] } download && one==new VersionItem("a","newer") && download.Target==root,"Another version was downloaded");
        shown=await Listed(all); s.Sent.Clear(); var question=await Answer(s,()=>UiWait.Tree(shown).OfType<Button>().Where(b=>b.Text==T(ClientKey.FilesRestore)).ElementAt(1).PerformClick(),true);
        await Says(s,Totals(ClientKey.FilesDownload,1,0,0,0),Totals(ClientKey.FilesRestore,1,0,0,0)); Check.Require(question==ClientText.Format(ClientKey.FilesRestoreQuestion,"a",First) && s.Sent[0] is ItemRestore { Items:[var back] } && back==new VersionItem("a","older"),"Another version was restored: "+question);
        await s.Until(()=>FilesJobs.All[1].Job is { Running:false } && !s.Reading,"the read after the restore");
        versions=()=>Task.FromResult(Screen.Failure(ApiResult.Failed)); await Listed("a|"+Screen.Reason); await Leave(s);
        var held=new TaskCompletionSource<ApiResult>(); s.Closing=()=>held.TrySetCanceled(); versions=()=>held.Task; await Details(s,"a",ClientKey.FilesVersions); await s.Until(()=>s.Sent[^1] is ItemRevisions,"held read");
        await s.Until(()=>WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<TextView>(Resource.Id.sheet_title) is { IsShown:true } title && title.Text==T(ClientKey.FilesVersions)),"sheet of the held read"); await Leave(s);
        s.Do(()=>{ Check.Require(s.Token.IsCancellationRequested,"Closing the sheet did not stop the read"); held.SetResult(new(ApiResult.Ok,new RevisionList(false,kept,false))); }); UiWait.Rest(s.Runner);
        await s.Until(()=>logged().Length==8,"every read and its end in the log"); var lines=logged();
        Check.Require(new[]{0,2,4,6}.All(i=>lines[i].StartsWith(LogLine.InProgressOutcome+"|")) && lines[1].StartsWith(ApiResult.Ok+"|") && lines[3].StartsWith(ApiResult.Ok+"|") && !lines[5].StartsWith(ApiResult.Ok+"|") && lines[7].StartsWith(LogLine.Stopped+"|"),"Log: "+string.Join(" / ",lines));
    });

    /// <summary>A file that Dropbox can draw offers its preview, and the sheet asks for that file. Notices the offer on a file or folder that has none, and a request for another file.</summary>
    private static async Task Previewed(Screen s)
    {
        s.Answer=Lists(_=>[Item("a.pdf") with { Preview=true },Item("b.bin")]); s.Frames=(_,_)=>Task.FromResult(Screen.Failure(ApiResult.Failed));
        await s.Open(First); await s.Shows("a.pdf|b.bin",""); Check.Require(!(await Details(s,"b.bin")).Contains(T(ClientKey.FilesPreview)),"A file without a preview offers one");
        Check.Require((await Details(s,"a.pdf",ClientKey.FilesPreview)).EndsWith("|"+Labels(ClientKey.FilesVersions,ClientKey.FilesPreview)),"No preview is offered");
        await s.Until(()=>Screen.Sheet<TextView>(Resource.Id.preview_line)?.Text==Screen.Reason,"why there is no preview"); Check.Require(s.Sent[^1] is ItemPreview { Account:"account-one",Path:"a.pdf" },"The preview of another file was asked for"); await Leave(s);
    }

    /// <summary>The phone is turned while Android's window for a folder is open: the page of the new activity shows the download that then starts. Notices an answer that is lost, one that goes to the old page, and an action that the new page does not list.</summary>
    internal static async Task<Main> TurnedWhilePicking(Instrumentation runner,Main main)
    {
        using var disk=new TestStorage(new SharedStorage(runner.TargetContext!)); var root=new Java.IO.File(disk.Root).CanonicalPath;
        var s=new Screen(runner,main) { Answer=Lists(_=>[Item("a")]),Act=Done }; FilesPage original=null!; SystemPickerStandIn? window=null;
        void Tab(Main at,int id) { runner.RunOnMainSync(()=>at.Navigation.SelectedItemId=id); UiWait.Rest(runner); }
        Tab(main,Resource.Id.tab_home); s.Do(()=>{ original=main.files; main.files=s.Page; });
        try {
            Tab(main,Resource.Id.tab_files); await s.Shows(First+"|"+Second+"|Third account",""); s.Tap(First); await s.Shows("a",""); await Details(s,"a",ClientKey.FilesDownload); var box=await Question(s);
            using(var redirect=new SystemPickerStandIn.Redirect()) {
                runner.AddMonitor(redirect);
                try { window=await UiWait.Opened<SystemPickerStandIn>(runner,()=>Check.Require(UiWait.Tree(box).OfType<Button>().Single(b=>b.Text==T(ClientKey.ChooseFolder)).PerformClick(),"Android's window")); } finally { runner.RemoveMonitor(redirect); }
            }
            Tab(main,Resource.Id.tab_home); var next=await UiWait.Opened<Main>(runner,main.Recreate); original=null!; main=next;
            await UiWait.Rendered(runner,next,()=>next.Snapshot.Items!=null,"the first status after the phone was turned"); // A new Screen stops the status, and without a first one the fin of Pairs never rests.
            var after=new Screen(runner,next) { Answer=s.Answer,Act=Done }; after.Do(()=>{ original=next.files; after.Page=new(next,original.Store(),after.Request); next.files=after.Page; });
            Tab(next,Resource.Id.tab_files); await after.Shows("a",""); Check.Require(!s.Sent.OfType<ItemDownload>().Any(),"The download started without a folder");
            using var data=Tree(root); runner.RunOnMainSync(()=>{ window.SetResult(Result.Ok,data); window.Finish(); });
            await Says(after,Totals(ClientKey.FilesDownload,1,0,0,0)); Check.Require(s.Sent.Concat(after.Sent).OfType<ItemDownload>().Single() is { Items:[var one] } sent && sent.Target==root && one==new VersionItem("a"),"The answer after the turn started something else");
            return next;
        } finally {
            runner.RunOnMainSync(()=>{ if(window is { IsFinishing:false }) window.Finish(); FilesJobs.All.Clear(); }); Tab(main,Resource.Id.tab_home);
            runner.RunOnMainSync(()=>{ if(original!=null) main.files=original; }); Tab(main,Resource.Id.tab_files);
        }
    }

    /// <summary>The phone is really turned inside a folder while items wait and an action runs: the new activity stands in the same folder, still knows which one it is, and shows, cancels and follows the action.</summary>
    internal static async Task<Main> Turned(Instrumentation runner,Main main)
    {
        var s=new Screen(runner,main) { Answer=Lists(path=>path=="" ? [Item("A",true),Item("top")] : []) }; FilesPage original=null!;
        var end=new TaskCompletionSource<ApiResult>(); Func<ItemOutcome,Task> tell=null!; CancellationToken running=default; s.Act=(_,output,token)=>{ tell=output; running=token; return end.Task; };
        void Tab(Main at,int id) { runner.RunOnMainSync(()=>at.Navigation.SelectedItemId=id); UiWait.Rest(runner); }
        Tab(main,Resource.Id.tab_home); s.Do(()=>{ original=main.files; main.files=s.Page; });
        try {
            Tab(main,Resource.Id.tab_files); await s.Shows(First+"|"+Second+"|Third account",""); s.Tap(First); await s.Shows("A|top","");
            await Details(s,"top",ClientKey.FilesLink); await Closed(s); await Details(s,"top",ClientKey.FilesMove); await Closed(s); s.Tap("A"); await s.Shows("",T(ClientKey.FilesEmpty)); Tab(main,Resource.Id.tab_home); s.Sent.Clear();
            var next=await UiWait.Opened<Main>(runner,main.Recreate); original=null!; main=next;
            await UiWait.Rendered(runner,next,()=>next.Snapshot.Items!=null,"the first status after the phone was turned"); // A new Screen stops the status, and without a first one the fin of Pairs never rests.
            var after=new Screen(runner,next) { Answer=Lists(path=>path=="" ? [Item("A",true) with { Id="id:impostor" },Item("top")] : []),Act=Done };
            // The page of the new activity has not been opened yet, so this is what Android gave it back.
            after.Do(()=>{ original=next.files; after.Page=new(next,original.Store(),after.Request); next.files=after.Page; });
            Tab(next,Resource.Id.tab_files); await after.Shows("",T(ClientKey.FilesEmpty)); after.Do(()=>Check.Require(after.Crumbs.EndsWith(First+"|A"),"Another place after turning: "+after.Crumbs));
            Press(after,Bar(after),ClientKey.FilesMoveHere); await Says(after,Totals(ClientKey.FilesLink,0,0,0,0),Totals(ClientKey.FilesMove,1,0,0,0));
            Check.Require(after.Sent.OfType<ItemMove>().Single().Moves.Single().ToParent==new LiveItem("A","id:A") && !after.Sent.OfType<ItemStat>().Any(),"The folder lost its identity when the phone was turned");
            await after.Until(()=>FilesJobs.All[1].Job is { Running:false } && !after.Reading,"the read after the move");
            Check.Require(!running.IsCancellationRequested,"Turning the phone stopped the action"); Press(after,await Job(after),ClientKey.Cancel); await Closed(after); Check.Require(running.IsCancellationRequested,"The new activity cannot cancel the action");
            after.Sent.Clear(); await tell(new("top",ApiResult.Cancelled)); end.SetResult(new(ApiResult.Partial)); await after.Until(()=>FilesJobs.All[0].Job is { Running:false },"the end of the action");
            await Says(after,Totals(ClientKey.FilesLink,0,0,0,1),Totals(ClientKey.FilesMove,1,0,0,0)); UiWait.Rest(after.Runner); Check.Require(after.Sent.Count==0 && s.Sent.Count==0,"The end of a link read a folder");
            return next;
        } finally { end.TrySetCanceled(); runner.RunOnMainSync(()=>{ FilesJobs.All.Clear(); FilesJobs.Waiting=null; }); Tab(main,Resource.Id.tab_home); runner.RunOnMainSync(()=>{ if(original!=null) main.files=original; }); Tab(main,Resource.Id.tab_files); }
    }
}
