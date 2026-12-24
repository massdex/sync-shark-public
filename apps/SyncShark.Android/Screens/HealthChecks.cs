#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Android.Content;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Builds the same observations for the screen, Home and the exported report; only the screen names the pairs.</summary>
internal static class HealthChecks
{
    internal enum Check { Notifications, Battery, ManualLaunch, Storage, Account, Network, Pairs }

    internal sealed record Row(Check Kind, int Level, int Detail, bool CanFix = false, int PairNumber = 0, DateTimeOffset? LastSync = null,
        string? PairId = null, bool CanCancel = false, bool CanStart = true, string? PairName = null)
    {
        /// <summary>What was checked, on a screen: a pair has its name.</summary>
        internal string Subject(Context context) => PairName ?? Kind switch
        {
            Check.Notifications => context.GetString(Resource.String.health_notifications),
            Check.Battery => context.GetString(Resource.String.health_battery),
            Check.ManualLaunch => context.GetString(Resource.String.health_launch),
            Check.Storage => context.GetString(Resource.String.health_storage),
            Check.Network => context.GetString(Resource.String.network_heading),
            Check.Account => ClientText.Get(ClientKey.Dropbox),
            _ => ClientText.Get(ClientKey.Pairs)
        };

        /// <summary>What was found, below the subject.</summary>
        internal string Finding(Context context)
        {
            var found = Detail == Resource.String.health_running ? ClientText.Get(ClientKey.HomeWatching) : context.GetString(Short.GetValueOrDefault(Detail, Detail));
            var more = Kind == Check.ManualLaunch ? context.GetString(Resource.String.health_launch_steps)
                : PairId != null ? string.Format(context.GetString(Resource.String.health_last_sync), Synced(context)) : null;
            return more == null ? found : found + Environment.NewLine + more;
        }

        private string Synced(Context context) => LastSync?.ToLocalTime().ToString("g") ?? context.GetString(Resource.String.health_no_sync);

        /// <summary>The whole sentence of the report, which counts the pairs and does not name them.</summary>
        internal string Text(Context context) => PairNumber == 0 ? context.GetString(Detail) : string.Format(context.GetString(Resource.String.health_pair),
            PairNumber, context.GetString(Detail), Synced(context));
    }

    // The words below a subject, for the sentences of the report that name their subject themselves.
    private static readonly Dictionary<int, int> Short = new()
    {
        [Resource.String.health_notif_ok] = Resource.String.allowed,
        [Resource.String.health_notif_off] = Resource.String.health_notifications_blocked,
        [Resource.String.health_battery_off] = Resource.String.health_battery_risk,
        [Resource.String.manual_launch_steps] = Resource.String.health_launch_check,
        [Resource.String.health_storage_ok] = Resource.String.allowed,
        [Resource.String.health_account_ok] = Resource.String.health_account_checked,
        [Resource.String.health_account_missing] = Resource.String.no_accounts,
        [Resource.String.health_wifi_ok] = Resource.String.health_wifi_free,
        [Resource.String.health_paused] = Resource.String.health_paused_by_you
    };

    private static readonly (StatusTone Tone, int Text) UnknownAccount = (StatusTone.Waiting, Resource.String.health_account_unknown);
    private static (StatusTone Tone, int Text) account = UnknownAccount;
    internal static event Action? AccountChanged;
    internal static int LastAccount => account.Text;

    internal static void AccountsChecked(AccountInfo[]? accounts)
    {
        var value = accounts == null ? UnknownAccount : Account(accounts);
        if (account == value) return;
        account = value;
        AccountChanged?.Invoke();
    }

    private static (StatusTone Tone, int Text) Account(AccountInfo[] accounts) =>
        accounts.Length == 0 ? (StatusTone.Attention, Resource.String.health_account_missing) :
        accounts.Any(a => a.Verified == false) ? (StatusTone.Attention, Resource.String.health_account_failed) :
        accounts.All(a => a.Verified == true) ? (StatusTone.Good, Resource.String.health_account_ok) : UnknownAccount;

    private static int Level(StatusTone tone) => tone switch
    {
        StatusTone.Good => Resource.String.health_ok,
        StatusTone.Waiting => Resource.String.health_warning,
        _ => Resource.String.health_problem
    };

    private static Row Of(Check kind, bool ok, int yes, int no) => new(kind, Level(ok ? StatusTone.Good : StatusTone.Attention), ok ? yes : no, !ok);

    /// <summary>What the phone must allow before it lets sync run in the background: the steps of Background Setup.</summary>
    internal static List<Row> Background(Context context)
    {
        List<Row> rows = [Of(Check.Notifications, SyncService.NotificationsAllowed(context), Resource.String.health_notif_ok, Resource.String.health_notif_off),
            Of(Check.Battery, !BatterySetup.ShouldWarn(context), Resource.String.health_battery_ok, Resource.String.health_battery_off)];
        if (BatterySetup.ManualLaunch) rows.Add(new(Check.ManualLaunch, Level(StatusTone.Waiting), Resource.String.manual_launch_steps, true));
        return rows;
    }

    /// <summary>The numbers over the checks: what needs the user, and what is fine.</summary>
    internal static (string Open, string Fine) Summary(Context context, IReadOnlyCollection<Row> rows)
    {
        int At(int level) => rows.Count(row => row.Level == level);
        string Counted(int one, int many, int count) => string.Format(context.GetString(count == 1 ? one : many), count);
        int problems = At(Resource.String.health_problem), warnings = At(Resource.String.health_warning), fine = At(Resource.String.health_ok);
        string?[] open = [problems == 0 ? null : Counted(Resource.String.health_one_problem, Resource.String.health_problems, problems),
            warnings == 0 ? null : Counted(Resource.String.health_one_warning, Resource.String.health_warnings, warnings)];
        return (problems + warnings == 0 ? context.GetString(Resource.String.health_all_ok) : string.Join(context.GetString(Resource.String.row_separator), open.Where(part => part != null)),
            Counted(Resource.String.health_one_check_fine, Resource.String.health_checks_fine, fine));
    }

    internal static List<Row> Read(ScreenActivity ui)
    {
        var rows = Background(ui);
        rows.Add(Of(Check.Storage, FolderAccess.Allowed, Resource.String.health_storage_ok, Resource.String.health_storage_off));
        rows.Add(new(Check.Account, Level(account.Tone), account.Text, account.Tone != StatusTone.Good));
        var network = NetworkPolicy.Evaluate(ui);
        rows.Add(Network(network));
        if (ui.Snapshot.Items == null)
        {
            rows.Add(new(Check.Pairs, Level(ui.Snapshot.Failed ? StatusTone.Attention : StatusTone.Waiting), Resource.String.health_pairs_unknown));
        }
        else
        {
            int index = 0;
            foreach (var pair in ui.Pairs) rows.Add(Pair(pair, ++index, network == NetworkPolicy.Decision.Allowed));
        }
        return rows;
    }

    internal static Row Network(NetworkPolicy.Decision decision) => decision switch
    {
        NetworkPolicy.Decision.WaitingForWifi => new(Check.Network, Level(StatusTone.Waiting), Resource.String.health_wifi_wait, true),
        NetworkPolicy.Decision.Offline => new(Check.Network, Level(StatusTone.Waiting), Resource.String.waiting_for_network, true),
        _ => new(Check.Network, Level(StatusTone.Good), Resource.String.health_wifi_ok)
    };

    internal static int RunnerState(bool paused, bool running, bool canSync) => paused ? Resource.String.health_paused :
        running ? Resource.String.health_running : canSync ? Resource.String.health_stopped : Resource.String.health_network_hold;

    private static Row Pair(PairInfo pair, int index, bool canSync)
    {
        var text = RunnerState(pair.Definition.Rules.Paused, pair.Running, canSync);
        StatusTone tone;
        if (PairStateMapper.Watched(pair)) tone = StatusTone.Good;
        else if (!pair.Running) tone = canSync ? StatusTone.Attention : StatusTone.Waiting;
        else
        {
            (tone, text) = pair.ObservationAttached == false ? (StatusTone.Attention, Resource.String.health_watcher_missing)
                : (StatusTone.Waiting, Resource.String.health_watcher_unknown);
        }
        return new(Check.Pairs, Level(tone), text, tone == StatusTone.Attention || pair.CanCancelRepair, index, pair.LastSuccessfulFullEnd,
            pair.Definition.Id, pair.CanCancelRepair, PairStateMapper.CanStartRepair(pair), pair.Definition.Name);
    }

    internal static string Report(Context context, IEnumerable<Row> checks) => string.Join(Environment.NewLine,
        checks.Select(c => ClientText.Format(ClientKey.HomeLine, context.GetString(c.Level), c.Text(context))));
}
