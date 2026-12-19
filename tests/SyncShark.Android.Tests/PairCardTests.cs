using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Drives the editor actions and the pair switch against the service fixture.</summary>
internal static class PairCardTests
{
    internal static async Task Run(Instrumentation runner, Main main, TestHost fixture)
    {
        const string first="pair", other="second";
        await Discard(runner,main,first); await Discard(runner,main,null);
        await fixture.Add(other,"/Second");
        runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_pairs;main.Snapshot.Refresh();});
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count==2);
        CompoundButton? Toggle(string name)=>UiWait.Tree(main.Page).OfType<CompoundButton>().FirstOrDefault(v=>v.IsShown &&
            v.Id==Resource.Id.pair_switch && ((ViewGroup)v.Parent!).FindViewById<TextView>(Resource.Id.pair_name_text)?.Text==name);
        foreach(bool enabled in new[]{false,true}) {
            await UiWait.Rendered(runner,main,()=>Toggle(other)?.Checked==!enabled);
            runner.RunOnMainSync(()=>Check.Require(Toggle(other)!.PerformClick(),other));
            await UiWait.Rendered(runner,main,()=>Toggle(other)?.Checked==enabled);
            Check.Require(fixture.Definition(first).Rules.Paused && fixture.Definition(other).Rules is {} rules && rules.Paused!=enabled && rules.ResumeAt==null,"Only the targeted saved pair changes");
        }
        await Refused(runner,main,fixture,other);
        runner.RunOnMainSync(()=>ActivityType(main));
    }
    private static async Task Discard(Instrumentation runner,Main main,string? id)
    {
        using var intent=new Intent(runner.TargetContext,typeof(PairActivity)).AddFlags(ActivityFlags.NewTask)!;
        if (id!=null) intent.PutExtra(nameof(PairId.Id),id);
        var editor=(PairActivity)runner.StartActivitySync(intent)!;
        await UiWait.Rendered(runner,editor,()=>editor.FindViewById(Resource.Id.editor_input)?.IsShown==true);
        ImageButton? Shown(int view)=>editor.FindViewById<ImageButton>(view) is {IsShown:true} button ? button : null;
        bool ActionsVisible()=>Shown(Resource.Id.save_pair)!=null && Shown(Resource.Id.discard_pair)!=null;
        await UiWait.Rendered(runner,editor,ActionsVisible);
        runner.RunOnMainSync(()=>FolderSettingsTests.Expand(editor,id==null ? Resource.String.expand_phone : Resource.String.expand_dropbox));
        runner.RunOnMainSync(()=>{
            var cancel=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById(Resource.Id.folder_cancel)).Single(v=>v?.IsShown==true)!;
            Check.Require(cancel.PerformClick(),nameof(Resource.Id.folder_cancel));
        });
        await UiWait.Rendered(runner,editor,ActionsVisible);
        runner.RunOnMainSync(()=>{
            var save=Shown(Resource.Id.save_pair)!;
            Check.Require(save.Drawable!=null && save.ContentDescription==editor.GetString(Resource.String.save) &&
                Equals(save.Parent,editor.FindViewById(Resource.Id.editor_tabs)!.Parent),nameof(Resource.Id.save_pair));
            editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(Discard);
            var discard=Shown(Resource.Id.discard_pair)!;
            Check.Require(discard.ContentDescription==ClientText.Get("DiscardRules") && discard.PerformClick(),nameof(Discard));
        });
        runner.WaitForIdleSync();
        var pairs=await main.Host.Rows<PairInfo>("pair.list",after=>new PageFrom(after));
        Check.Require(pairs.Single().Definition.Name!=nameof(Discard),"Discard persisted or removed a draft");
    }
    private static async Task Refused(Instrumentation runner,Main main,TestHost fixture,string other)
    {
        runner.RunOnMainSync(()=>{
            var rows=new PairRows(main);var parent=new ListView(main);var live=main.Pairs.Single(p=>p.Definition.Id==other);
            rows.Update([live]);var row=rows.GetView(0,null,parent);
            rows.Update([live with {Definition=live.Definition with {Id=""}}]);rows.GetView(0,row,parent);
            var toggle=row.FindViewById<CompoundButton>(Resource.Id.pair_switch)!;
            Check.Require(!toggle.Enabled,"Unsaved pairs must not send a command");
            rows.Update([live with {Definition=live.Definition with {Id=nameof(Refused)}}]);rows.GetView(0,row,parent);
            main.Message(""); Check.Require(toggle.PerformClick() && toggle.Checked,"Unconfirmed pause shown as applied");
        });
        await UiWait.Rendered(runner,main,()=>main.FindViewById(Resource.Id.screen_message)?.IsShown==true);
        Check.Require(!fixture.Definition(other).Rules.Paused && fixture.Definition("pair").Rules.Paused,"A refused request changed another pair");
    }
    private static void ActivityType(Main main)
    {
        var list=new ListView(main);var rows=new ActivityRows(main,null,_=>{});
        var line=new RunLine(0,"pair",nameof(ActivityType),DateTimeOffset.Now,new(RunEventKind.Effect,nameof(Op.DeleteRemote),"file.txt","",nameof(Side.Remote)));
        rows.Update(list,[new(line,null,"pair")]);var row=rows.GetView(0,null,list);
        int width=(int)(360*main.Resources!.DisplayMetrics!.Density);
        row.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(0,MeasureSpecMode.Unspecified));
        row.Layout(0,0,width,row.MeasuredHeight);var detail=row.FindViewById<TextView>(Resource.Id.row_detail)!;
        Check.Require(detail.Text==ClientText.Get(ClientKey.EffectDeleteRemote) && detail.MaxLines>1 &&
            Enumerable.Range(0,detail.LineCount).All(i=>detail.Layout!.GetEllipsisCount(i)==0),nameof(ActivityType));
        var work=line with {At=null,Event=line.Event with {What=nameof(Op.Upload),Outcome=LogLine.InProgressOutcome,Size=2200000},BytesDone=1200000};
        rows.Update(list,[new(work,null,"pair")]);
        row=rows.GetView(0,row,list);
        var bar=row.FindViewById<ProgressBar>(Resource.Id.row_progress)!;
        Check.Require(!bar.Indeterminate && bar.Visibility==ViewStates.Visible && row.FindViewById<TextView>(Resource.Id.row_size)!.Text==RunLineText.Size(work)
            && row.FindViewById(Resource.Id.activity_menu)!.Visibility==ViewStates.Gone && row.FindViewById(Resource.Id.row_working)!.Visibility==ViewStates.Visible,nameof(ActivityType));
        rows.Update(list,[new(line,null,"pair")]);
        row=rows.GetView(0,row,list);
        Check.Require(bar.Visibility==ViewStates.Gone && row.FindViewById(Resource.Id.row_completed)!.Visibility==ViewStates.Visible &&
            row.FindViewById(Resource.Id.activity_menu)!.Visibility==ViewStates.Visible,nameof(ActivityType));
    }
}
