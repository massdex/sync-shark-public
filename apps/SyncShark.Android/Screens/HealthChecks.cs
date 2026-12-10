using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Builds the same identifier-free observations for the screen, Home badge and exported report.</summary>
internal static class HealthChecks
{
    internal sealed record Row(int Level,string Detail,int Fix=0);
    internal static int Account(AccountInfo[] accounts) => accounts.Length==0 ? Resource.String.health_account_missing :
        accounts.All(a=>a.AccountType!=null || a.UsedBytes.HasValue) ? Resource.String.health_account_ok : Resource.String.health_account_failed;

    internal static List<Row> Read(ScreenActivity ui,int account)
    {
        var rows=new List<Row>();
        void Add(bool ok,int yes,int no,int fix) => rows.Add(new(ok?Resource.String.health_ok:Resource.String.health_problem,ui.GetString(ok?yes:no),ok?0:fix));
        var notifications=(NotificationManager)ui.GetSystemService(Context.NotificationService);
        Add(notifications.AreNotificationsEnabled(),Resource.String.health_notif_ok,Resource.String.health_notif_off,Resource.String.notification_settings);
        Add(!BatterySetup.ShouldWarn(ui),Resource.String.health_battery_ok,Resource.String.health_battery_off,Resource.String.background_setup);
        if(BatterySetup.ManualLaunch) rows.Add(new(Resource.String.health_warning,ui.GetString(Resource.String.manual_launch_steps),Resource.String.manual_launch_steps));
        Add(global::Android.OS.Environment.IsExternalStorageManager,Resource.String.health_storage_ok,Resource.String.health_storage_off,Resource.String.health_storage_off);
        rows.Add(new(account==Resource.String.health_account_ok?Resource.String.health_ok:account==Resource.String.health_account_unknown?Resource.String.health_warning:Resource.String.health_problem,
            ui.GetString(account),account==Resource.String.health_account_ok?0:Resource.String.dropbox_accounts));
        var held=NetworkPolicy.WaitingForWifi(ui);
        rows.Add(new(held?Resource.String.health_warning:Resource.String.health_ok,ui.GetString(held?Resource.String.health_wifi_wait:Resource.String.health_wifi_ok),held?Resource.String.network_heading:0));
        if(ui.Snapshot.Items==null) rows.Add(new(ui.Snapshot.Failed?Resource.String.health_problem:Resource.String.health_warning,ui.GetString(Resource.String.health_pairs_unknown)));
        else { int index=0; var allowed=NetworkPolicy.CanSync(ui); foreach(var pair in ui.Pairs) AddPair(ui,rows,pair,++index,allowed); }
        return rows;
    }

    internal static int Watcher(bool paused,bool running,bool canSync) => paused?Resource.String.health_paused:running?Resource.String.health_watching:
        canSync?Resource.String.health_stopped:Resource.String.health_network_hold;

    private static void AddPair(ScreenActivity ui,List<Row> rows,PairInfo pair,int index,bool canSync)
    {
        var state=Watcher(pair.Definition.Rules.Paused,pair.Running,canSync);
        var level=state==Resource.String.health_stopped?Resource.String.health_problem:state==Resource.String.health_network_hold?Resource.String.health_warning:Resource.String.health_ok;
        var last=pair.LastSuccessfulFullEnd?.ToLocalTime().ToString("g") ?? ui.GetString(Resource.String.health_no_sync);
        rows.Add(new(level,string.Format(ui.GetString(Resource.String.health_pair),index,ui.GetString(state),last),state==Resource.String.health_stopped?Resource.String.health_repair:0));
    }

    internal static string Report(Context context,IEnumerable<Row> checks) => string.Join(Environment.NewLine,
        checks.Select(c=>string.Format(context.GetString(Resource.String.health_line),context.GetString(c.Level),c.Detail)));
}
