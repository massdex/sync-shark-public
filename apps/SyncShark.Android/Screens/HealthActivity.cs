using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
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
    private void Show()
    {
        var checks=HealthChecks.Read(this);
        if(displayed!=null && displayed.SequenceEqual(checks)) return;
        displayed=checks;
        StartPage(GetString(Resource.String.health_title));
        int gap=Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter); Page.SetPadding(gap,gap,gap,gap);
        foreach(var check in checks) {
            var row=ListRow.Create(Page); ListRow.Bind(row,Resource.Drawable.ic_activity,GetString(check.Level),check.Text(this));
            row.FindViewById<global::Android.Widget.TextView>(Resource.Id.row_detail).SetMaxLines(int.MaxValue);
            if(check.Fix!=0) {
                var fix=new Google.Android.Material.Button.MaterialButton(this){Text=GetString(Resource.String.health_fix)};
                ListRow.Trailing(row).AddView(fix); fix.Click+=(_,_)=>Fix(check);
            }
            Page.AddView(row);
        }
        Button(GetString(Resource.String.health_repair),()=>Repair(null));
        Button(GetString(Resource.String.health_copy),()=>{
            var clipboard=(ClipboardManager)GetSystemService(ClipboardService);
            clipboard.PrimaryClip=ClipData.NewPlainText(GetString(Resource.String.health_title),HealthChecks.Report(this,checks));
        });
    }
    private void Fix(HealthChecks.Row check)
    {
        var action=check.Fix;
        if(action==Resource.String.notification_settings) BatterySetup.FixNotifications(this);
        else if(action==Resource.String.manual_launch_steps) BatterySetup.ShowGuidance(this);
        else if(action==Resource.String.health_repair) Repair(check.PairId);
        else if(action==Resource.String.dropbox_accounts) {
            SetResult(Result.Ok,new Intent().PutExtra(Main.PeerResult,Resource.Id.tab_settings)); Finish();
        } else if(action==Resource.String.network_heading) StartActivity(new Intent(SystemSettings.ActionWifiSettings));
        else if(action==Resource.String.health_storage_off) FolderAccess.OpenSettings(this);
        else if(action==Resource.String.background_setup) StartActivity(new Intent(SystemSettings.ActionRequestIgnoreBatteryOptimizations,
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
            var result=await Host.Request(ScreenHost.Method(CommandKeys.Repair),new RepairPair(pair));
            if(result.IsOk()) done++;
        }
        if(!IsDestroyed && !IsFinishing) Message(string.Format(GetString(Resource.String.health_repair_result),done,eligible.Length));
    });
}
