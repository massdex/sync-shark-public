using System;
using System.Collections.Generic;
using System.Linq;
using Android.Content;
using SyncShark.Android.Storage;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Builds the same identifier-free observations for the screen, Home badge and exported report.</summary>
internal static class HealthChecks
{
    internal enum Check { Notifications, Battery, ManualLaunch, Storage, Account, Network, Pairs }
    internal sealed record Row(Check Kind,int Level,int Detail,bool CanFix=false,int PairNumber=0,DateTimeOffset? LastSync=null,string PairId=null,bool CanCancel=false,bool CanStart=true)
    {
        internal string Text(Context context) => PairNumber==0?context.GetString(Detail):string.Format(context.GetString(Resource.String.health_pair),
            PairNumber,context.GetString(Detail),LastSync?.ToLocalTime().ToString("g") ?? context.GetString(Resource.String.health_no_sync));
    }
    internal static event Action AccountChanged;
    internal static int LastAccount { get; private set; } = Resource.String.health_account_unknown;
    internal static void AccountsChecked(AccountInfo[] accounts)
    {
        var value=accounts==null?Resource.String.health_account_unknown:Account(accounts);
        if(LastAccount==value) return;
        LastAccount=value; AccountChanged?.Invoke();
    }
    internal static int Account(AccountInfo[] accounts) => accounts.Length==0 ? Resource.String.health_account_missing :
        accounts.Any(a=>a.Verified==false) ? Resource.String.health_account_failed :
        accounts.All(a=>a.Verified==true) ? Resource.String.health_account_ok : Resource.String.health_account_unknown;

    internal static List<Row> Read(ScreenActivity ui)
    {
        var account=LastAccount;
        var rows=new List<Row>();
        void Add(Check kind,bool ok,int yes,int no) => rows.Add(new(kind,ok?Resource.String.health_ok:Resource.String.health_problem,ok?yes:no,!ok));
        Add(Check.Notifications,SyncService.NotificationsAllowed(ui),Resource.String.health_notif_ok,Resource.String.health_notif_off);
        Add(Check.Battery,!BatterySetup.ShouldWarn(ui),Resource.String.health_battery_ok,Resource.String.health_battery_off);
        if(BatterySetup.ManualLaunch) rows.Add(new(Check.ManualLaunch,Resource.String.health_warning,Resource.String.manual_launch_steps,true));
        Add(Check.Storage,FolderAccess.Allowed,Resource.String.health_storage_ok,Resource.String.health_storage_off);
        rows.Add(new(Check.Account,account==Resource.String.health_account_ok?Resource.String.health_ok:account==Resource.String.health_account_unknown?Resource.String.health_warning:Resource.String.health_problem,
            account,account!=Resource.String.health_account_ok));
        var network=NetworkPolicy.Evaluate(ui);
        var held=network==NetworkPolicy.Decision.WaitingForWifi;
        rows.Add(new(Check.Network,held?Resource.String.health_warning:Resource.String.health_ok,held?Resource.String.health_wifi_wait:Resource.String.health_wifi_ok,held));
        if(ui.Snapshot.Items==null) rows.Add(new(Check.Pairs,ui.Snapshot.Failed?Resource.String.health_problem:Resource.String.health_warning,Resource.String.health_pairs_unknown));
        else { int index=0; var allowed=network==NetworkPolicy.Decision.Allowed; foreach(var pair in ui.Pairs) AddPair(rows,pair,++index,allowed); }
        return rows;
    }

    internal static int RunnerState(bool paused,bool running,bool canSync) => paused?Resource.String.health_paused:running?Resource.String.health_running:
        canSync?Resource.String.health_stopped:Resource.String.health_network_hold;

    private static void AddPair(List<Row> rows,PairInfo pair,int index,bool canSync)
    {
        var state=RunnerState(pair.Definition.Rules.Paused,pair.Running,canSync);
        if(state==Resource.String.health_running && pair.ObservationAttached!=true)
            state=pair.ObservationAttached==false?Resource.String.health_watcher_missing:Resource.String.health_watcher_unknown;
        bool repair=state==Resource.String.health_stopped || state==Resource.String.health_watcher_missing;
        var level=repair?Resource.String.health_problem:state==Resource.String.health_network_hold || state==Resource.String.health_watcher_unknown?Resource.String.health_warning:Resource.String.health_ok;
        rows.Add(new(Check.Pairs,level,state,repair || pair.CanCancelRepair,index,pair.LastSuccessfulFullEnd,pair.Definition.Id,pair.CanCancelRepair,SyncShark.Host.Presentation.PairStateMapper.CanStartRepair(pair)));
    }

    internal static string Report(Context context,IEnumerable<Row> checks) => string.Join(Environment.NewLine,
        checks.Select(c=>string.Format(context.GetString(Resource.String.health_line),context.GetString(c.Level),c.Text(context))));
}
