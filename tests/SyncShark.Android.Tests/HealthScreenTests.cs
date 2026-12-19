using Android.App;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SystemSettings=Android.Provider.Settings;

namespace SyncShark.Android.Tests;

/// <summary>Exercises the painted Health rows, their viewport and their Fix controls.</summary>
internal static class HealthScreenTests
{
    private sealed class Capture : Instrumentation.ActivityMonitor
    {
        internal Intent? Opened;
        public override Instrumentation.ActivityResult OnStartActivity(Intent intent)
        {
            Opened=intent;
            return new(global::Android.App.Result.Canceled,null);
        }
    }
    internal static async Task Run(Instrumentation runner,TestHost fixture)
    {
        using var intent=new Intent(runner.TargetContext,typeof(HealthActivity)).AddFlags(ActivityFlags.NewTask)!;
        var health=(HealthActivity)runner.StartActivitySync(intent)!;
        try {
            await UiWait.Rendered(runner,health,()=>health.Pairs.Count==2 && !health.Page.IsLayoutRequested && health.Page.Height>0);
            await Anchor(runner,health,fixture);
            runner.RunOnMainSync(()=>{
                var checks=HealthChecks.Read(health).Select(c=>c.PairId!=null?c with {CanFix=true,Detail=Resource.String.health_stopped}:
                    c.Kind==HealthChecks.Check.Notifications?c with {CanFix=true,Detail=Resource.String.health_notif_off}:c).ToList();
                health.Display(checks);
                View Fix(HealthChecks.Row check)=>ListRow.Trailing(health.Page.GetChildAt(checks.IndexOf(check))!).GetChildAt(0)!;
                var target=checks.Single(c=>c.PairId=="second"); var fix=(Button)Fix(target);
                health.Display(checks.Select(c=>c==target ? c with {CanCancel=true,CanStart=false} : c).ToList());
                Check.Require(fix.Enabled && fix.Text==health.GetString(Resource.String.cancel),"A user Repair must offer Cancel");
                health.Display(checks.Select(c=>c==target ? c with {CanCancel=false,CanStart=false} : c).ToList());
                Check.Require(!fix.Enabled && fix.Text==health.GetString(Resource.String.health_fix),"A protected Repair must disable Fix");
                health.Display(checks);
                using var monitor=new Capture(); runner.AddMonitor(monitor);
                try {
                    Check.Require(Fix(checks.Single(c=>c.Kind==HealthChecks.Check.Notifications)).PerformClick(),nameof(HealthScreenTests));
                    Check.Require(monitor.Opened?.Action==SystemSettings.ActionChannelNotificationSettings &&
                        monitor.Opened.GetStringExtra(SystemSettings.ExtraAppPackage)==health.PackageName &&
                        monitor.Opened.GetStringExtra(SystemSettings.ExtraChannelId)==SyncService.Channel,nameof(SyncService.Channel));
                } finally { runner.RemoveMonitor(monitor); }
                Check.Require(Fix(checks.Single(c=>c.PairId=="second")).PerformClick(),nameof(HealthActivity));
            });
            await UiWait.Rendered(runner,health,()=>health.FindViewById<TextView>(Resource.Id.screen_message)?.Text==string.Format(health.GetString(Resource.String.health_repair_result),1,1));
        } finally { runner.RunOnMainSync(health.Finish); }
    }

    private static async Task Anchor(Instrumentation runner,HealthActivity health,TestHost fixture)
    {
        ScrollView scroll=null!; View row=null!; TextView detail=null!; int inset=0,oldTop=0;
        var placed=new TaskCompletionSource();
        runner.RunOnMainSync(()=>{
            var checks=HealthChecks.Read(health);
            string text=checks.Single(c=>c.PairId=="second").Text(health);
            detail=UiWait.Tree(health.Page).OfType<TextView>().Single(v=>v.Id==Resource.Id.row_detail && v.Text==text);
            row=detail;
            while(row.FindViewById(Resource.Id.row_trailing)==null) row=(View)row.Parent!;
            scroll=(ScrollView)health.Page.Parent!;
            var size=scroll.LayoutParameters!; size.Height=row.Height; scroll.LayoutParameters=size;
            FoundationTests.AfterLayout(scroll,placed);
        });
        await placed.Task.WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        runner.RunOnMainSync(()=>{
            detail.FocusableInTouchMode=true; Check.Require(detail.RequestFocus(),nameof(View.RequestFocus));
            oldTop=row.Top; scroll.ScrollTo(0,oldTop); inset=oldTop-scroll.ScrollY;
            Check.Require(scroll.ScrollY>0 && inset==0,nameof(Anchor));
        });
        // Pair ordering is by id: the new pair changes both the target's position and its displayed number.
        await fixture.Add("before","/Before");
        try {
            runner.RunOnMainSync(health.Snapshot.Refresh);
            await UiWait.Rendered(runner,health,()=>health.Pairs.Count==3 && row.Top>oldTop && !health.Page.IsLayoutRequested &&
                detail.Text==HealthChecks.Read(health).Single(c=>c.PairId=="second").Text(health) && detail.HasFocus && row.Top-scroll.ScrollY==inset,nameof(Anchor));
        } finally { await fixture.Store.Pairs.RemoveAsync("before",default); fixture.Accounts.Remove("before"); }
    }
}
