using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SystemSettings=Android.Provider.Settings;

namespace SyncShark.Android.Screens;

/// <summary>Displays local health observations and routes each action to the owner of that setting.</summary>
[Activity(Theme="@style/ShellTheme",Exported=false)]
public sealed class HealthActivity : ScreenActivity
{
    internal static void Open(Main ui) => ui.StartActivityForResult(new Intent(ui,typeof(HealthActivity)),Main.EditRequest);
    private List<HealthChecks.Row> displayed;
    private StableRows<(HealthChecks.Check,string),HealthChecks.Row> rows;
    /// <summary>Builds the health screen.</summary>
    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state); Navigation.Visibility=ViewStates.Gone; Back.Enabled=true;
    }
    /// <summary>Starts listening for account changes.</summary>
    protected override void OnStart() { base.OnStart(); HealthChecks.AccountChanged+=Show; }
    /// <summary>Stops listening for account changes.</summary>
    protected override void OnStop() { HealthChecks.AccountChanged-=Show; base.OnStop(); }
    /// <summary>Refreshes the shown checks.</summary>
    protected override void OnResume() { base.OnResume(); Show(); }
    internal override void PairsChanged() { base.PairsChanged(); Show(); }
    internal override void LeaveTask() => Finish();
    internal override bool SelectPeer(int id) => false;
    private void Show() => Display(HealthChecks.Read(this));
    internal void Display(List<HealthChecks.Row> checks)
    {
        if(displayed!=null && displayed.SequenceEqual(checks)) return;
        displayed=checks;
        if(rows==null) BuildPage();
        rows.Update(checks);
    }
    private void BuildPage()
    {
        StartPage(GetString(Resource.String.health_title));
        int gap=Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter); Page.SetPadding(gap,gap,gap,gap);
        rows=new(Page,c=>(c.Kind,c.PairId),c=>{
            var row=ListRow.Create(Page);
            row.FindViewById<TextView>(Resource.Id.row_detail).SetMaxLines(int.MaxValue);
            var fix=new Google.Android.Material.Button.MaterialButton(this){Text=GetString(Resource.String.health_fix)};
            fix.Click+=(_,_)=>Fix(c.Kind,c.PairId,fix.Selected); ListRow.Trailing(row).AddView(fix); return row;
        },(row,c)=>{
            ListRow.Bind(row,Resource.Drawable.ic_activity,GetString(c.Level),c.Text(this));
            var fix=(Button)ListRow.Trailing(row).GetChildAt(0);
            fix.Selected=c.CanCancel;
            fix.Text=GetString(c.CanCancel ? Resource.String.cancel : Resource.String.health_fix);
            fix.Enabled=c.CanCancel || c.CanStart;
            ListRow.Trailing(row).Visibility=c.CanFix?ViewStates.Visible:ViewStates.Gone;
        });
        Button(GetString(Resource.String.health_repair),()=>Repair(null));
        Button(GetString(Resource.String.health_copy),()=>{
            var clipboard=(ClipboardManager)GetSystemService(ClipboardService);
            clipboard.PrimaryClip=ClipData.NewPlainText(GetString(Resource.String.health_title),HealthChecks.Report(this,displayed));
        });
    }
    private void Fix(HealthChecks.Check action,string pairId,bool cancel)
    {
        if(action==HealthChecks.Check.Notifications) BatterySetup.FixNotifications(this);
        else if(action==HealthChecks.Check.ManualLaunch) BatterySetup.ShowGuidance(this);
        else if(action==HealthChecks.Check.Pairs && cancel) Run(async()=>{
            var result=await Host.Repair(pairId,true);
            if(!result.IsOk()) Message(ScreenHost.Failure(result));
        });
        else if(action==HealthChecks.Check.Pairs) Repair(pairId);
        else if(action==HealthChecks.Check.Account) {
            SetResult(Result.Ok,new Intent().PutExtra(Main.PeerResult,Resource.Id.tab_settings)); Finish();
        } else if(action==HealthChecks.Check.Network) StartActivity(new Intent(SystemSettings.ActionWifiSettings));
        else if(action==HealthChecks.Check.Storage) FolderAccess.OpenSettings(this);
        else if(action==HealthChecks.Check.Battery) StartActivity(new Intent(SystemSettings.ActionRequestIgnoreBatteryOptimizations,
            global::Android.Net.Uri.FromParts("package",PackageName,null)));
    }
    /// <summary>Re-runs the checks after a permission answer.</summary>
    public override void OnRequestPermissionsResult(int code,string[] permissions,global::Android.Content.PM.Permission[] grants)
    {
        base.OnRequestPermissionsResult(code,permissions,grants); BatterySetup.PermissionResult(this,code,grants,false); Show();
    }
    private void Repair(string pairId) => Run(async()=>{
        string[] eligible=pairId!=null ? [pairId] : (await Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after=>new PageFrom(after,DefinitionOnly:true)))
            .Where(p=>!p.Definition.Rules.Paused).Select(p=>p.Definition.Id).ToArray();
        if(eligible.Length==0) { Message(GetString(Resource.String.health_no_repair)); return; }
        var done=0;
        foreach(var pair in eligible) {
            var result=await Host.Repair(pair,false);
            if(result.IsOk()) done++;
        }
        if(!IsDestroyed && !IsFinishing) Message(string.Format(GetString(Resource.String.health_repair_result),done,eligible.Length));
    });
}
