using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.MaterialSwitch;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
using StatusIconStyle = SyncShark.Core.Contracts.StatusIconStyle;

namespace SyncShark.Android.Screens;

/// <summary>Device preferences and provider connections for the Settings destination.</summary>
internal sealed class Settings(Main ui)
{
    private string? pendingAccountFailure;
    private CancellationTokenSource? visible;
    private readonly SettingsCopy backup = new(ui);
    internal bool NeedsRefresh { get; set; }
    /// <summary>Shows the accounts of the last answer with the pairs of now; null while there is no answer.</summary>
    internal Action? PairsChanged { get; private set; }

    internal void Stop()
    {
        PairsChanged = null;
        visible?.Cancel();
        visible?.Dispose();
        visible = null;
        NeedsRefresh = true;
    }

    internal void Show()
    {
        Stop();
        visible = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        var token = visible.Token;
        NeedsRefresh = false;
        ui.StartPage(ClientText.Get(ClientKey.SettingsPage));
        if (pendingAccountFailure != null)
        {
            ui.Message(pendingAccountFailure);
            pendingAccountFailure = null;
        }
        var page = ui.Page;
        var gap = ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        page.SetPadding(gap, 0, gap, gap);
        var connections = Section(ui.GetString(Resource.String.dropbox_accounts));
        var accounts = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        connections.AddView(accounts);
        var connect = SettingsCard.Row(connections, ui.GetString(Resource.String.connect_dropbox_account), null, GlyphPaths.Add, () => ui.Run(async () => Change(await Connect(ui))));
        SettingsCard.Switch(Section(ui.GetString(Resource.String.network_heading)), Resource.String.mobile_data_hint,
            DeviceSwitch(ui, ClientKey.MobileData, () => NetworkPolicy.MobileData(ui), allowed => NetworkPolicy.SetMobileData(ui, allowed), work => ui.Run(work)));
        ShowAppearance();
        SettingsCard.Row(Section(ClientText.Get(ClientKey.AllPairs)),ClientText.Get(ClientKey.RulesLabel),null,GlyphPaths.Next,() => IgnoreActivity.Open(ui));
        ShowServiceSettings();
        var bin = ClientText.Get(ClientKey.RecoveryBinTitle);
        new SettingsBin(ui, Section(bin), bin, token).Show();
        ShowBackup();
        new AppUpdates(ui, Section(ClientText.Get(ClientKey.UpdatesTitle)), token).Show();
        var diagnostics = Section(ClientText.Get(ClientKey.DiagnosticsTitle));
        SettingsCard.Row(diagnostics, ui.GetString(Resource.String.health_title), null, GlyphPaths.Next, () => HealthActivity.Open(ui));
        SettingsCard.Row(diagnostics, ClientText.Get(ClientKey.ExportDiagnostics), null, GlyphPaths.Next, () => ui.Run(() => Diagnostics.Share(ui, token), token));
        ui.Run(() => ShowAccounts(page, accounts, connect, token), token);
    }

    private async Task ShowAccounts(LinearLayout page, LinearLayout accounts, View connect, CancellationToken token)
    {
        var method = ScreenHost.Method(nameof(AccountList));
        AccountInfo[] known = [];
        (AccountInfo Account, bool Connected, int? Pairs)[]? shown = null;
        AccountInfo[]? read = null;
        try { read = ScreenHost.Value<AccountInfo[]>(await new ScreenHost(token).Call(method, new AccountList())); }
        finally { Checked(read); }

        // The rows, Home and the diagnostics have the same set of accounts.
        void Checked(AccountInfo[]? rows)
        {
            if (token.IsCancellationRequested) return;
            HealthChecks.AccountsChecked(rows);
            if (rows == null || ui.Page != page) return;
            known = rows;
            Draw();
            PairsChanged = Draw;
        }

        // As on Windows, rows that would say the same stay. While the pairs are not known, so does an account that only they can name.
        void Draw()
        {
            var now = Accounts(ui, known).UnionBy((ui.Snapshot.Items == null && shown != null ? shown : []).Select(r => r with { Connected = false, Pairs = null }), r => r.Account.Id).ToArray();
            if (shown?.SequenceEqual(now) == true) return;
            shown = now;
            accounts.RemoveAllViews();
            if (known.Length == 0) SettingsCard.Note(accounts, ui.GetString(Resource.String.no_accounts));
            SettingsCard.Say(connect, known.Length == 0 ? ui.GetString(Resource.String.connect_dropbox_account) : ClientText.Get(ClientKey.ConnectAnotherAccount), null, GlyphPaths.Add);
            foreach (var (account, connected, pairs) in now) Account(accounts, account, connected, pairs, () => Refresh(account.Id), token);
        }

        // Without an answer nobody knows whether this account still works; the others keep what was found.
        async Task Refresh(string id)
        {
            AccountInfo[] now = [.. known.Where(a => a.Id == id).Select(a => a with { Verified = null })];
            try { now = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call(method, new AccountList(id))); }
            finally { Checked([.. known.SelectMany(a => a.Id == id ? now : [a]).UnionBy(now, a => a.Id)]); } // An account that was not connected can be by now.
        }
    }

    /// <summary>The accounts of the saved pairs in the order of the pairs, connected or not, then the other connected ones, as on Windows. Each has the number of its pairs, null while the pairs are not known.</summary>
    internal static IEnumerable<(AccountInfo Account, bool Connected, int? Pairs)> Accounts(ScreenActivity ui, AccountInfo[] connected)
    {
        var pairs = ui.Pairs.ToLookup(p => p.Definition.ConnectionId);
        int? Count(string id) => ui.Snapshot.Items == null ? null : pairs[id].Count();
        var known = connected.ToDictionary(a => a.Id);
        return pairs.Select(g => g.Key).Union(known.Keys).Select(id => (known.GetValueOrDefault(id) ?? new(id), known.ContainsKey(id), Count(id)));
    }

    private void ShowAppearance()
    {
        var card = Section(ClientText.Get(ClientKey.AppearanceRow));
        SettingsCard.Choice(card, ClientText.Get(ClientKey.ThemeChoice), Appearance.Themes, ui.Appearance.Theme, ui.Appearance.Label, Select);
        SettingsCard.Choice(card, ClientText.Get(ClientKey.StatusIconStyleTitle), Enum.GetValues<StatusIconStyle>(), ui.Appearance.Badges, v => ClientText.Get(v.ToString()), Select);

        void Select<T>(T value) where T : struct, Enum => ui.Run(async () =>
        {
            await ui.Appearance.Save(value);
            if (!ui.IsFinishing && !ui.IsDestroyed) ui.Recreate();
        });
    }

    private void ShowBackup()
    {
        var card = Section(ClientText.Get(ClientKey.Backup));
        SettingsCard.Row(card, ClientText.Get(ClientKey.SaveBackup), null, GlyphPaths.Next, backup.Save);
        SettingsCard.Row(card, ClientText.Get(ClientKey.FilesRestore), null, GlyphPaths.Next, backup.Restore);
        backup.Show(SettingsCard.Note(card, string.Empty));
    }

    internal static async Task<ApiResult?> Connect(ScreenActivity ui)
    {
        if (!NetworkPolicy.HasInternet(ui))
        {
            ui.Message(ui.GetString(Resource.String.sign_in_offline));
            return null;
        }
        ui.Message(null, Resource.String.sign_in_offline);
        return await ui.Host.Request(ScreenHost.Method(CommandKeys.AccountsConnect), new Empty());
    }

    private void ShowServiceSettings()
    {
        var card = Section(ui.GetString(Resource.String.background_sync));
        SettingsCard.Row(card, ClientText.Get(ClientKey.AutomaticSync), ClientText.Get(ClientKey.AutomaticSyncHint), GlyphPaths.Next, PauseAll);
        var allowed = SyncService.NotificationsAllowed(ui);
        HealthActivity.Mark(SettingsCard.Row(card, ui.GetString(Resource.String.notification_settings), allowed ? null : ui.GetString(Resource.String.health_notifications_blocked),
            GlyphPaths.Next, () => BatterySetup.OpenNotifications(ui)), Resource.String.health_problem);
        if (BatterySetup.IsHonor)
        {
            SettingsCard.Switch(card, Resource.String.magic_capsule_detail,
                DeviceSwitch(ui, ClientKey.MagicCapsule, SyncService.MagicCapsule, SyncService.SetMagicCapsule, work => ui.Run(work)));
        }
        // Nobody can read the launch switches of these phones, so there the line always asks for a look.
        var (setup, level) = BatterySetup.ManualLaunch ? (Resource.String.health_launch_check, Resource.String.health_warning) : (Resource.String.health_battery_risk, Resource.String.health_problem);
        HealthActivity.Mark(SettingsCard.Row(card, ui.GetString(Resource.String.background_setup), BatterySetup.ManualLaunch || BatterySetup.ShouldWarn(ui) ? ui.GetString(setup) : null,
            GlyphPaths.Next, () => BatterySetup.ShowGuidance(ui)), level);
    }

    // As the tray of Windows: every pair paused offers Resume, anything else the shared pause choices.
    private void PauseAll()
    {
        var question = DetailSheet.Confirmation(ui).SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { });
        var resume = ClientText.Get(ClientKey.ResumeSync);
        if (PairStateMapper.AllPaused(ui.Pairs)) question.SetTitle(resume).SetMessage(ClientText.Get(ClientKey.ResumeAll)).SetPositiveButton(resume, (_, _) => Send(false, null));
        else question.SetTitle(ClientText.Get(ClientKey.PauseAll)).SetMessage(ClientText.Get(ClientKey.PauseChanges))
            .SetItems(PauseChoice.All.Select(c => ClientText.Get(c.TextKey)).ToArray(), index => Send(true, PauseChoice.ResumeAt(PauseChoice.All[index].Choice)));
        question.Show();

        void Send(bool pause, DateTimeOffset? end) => ui.Run(async () =>
        {
            var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.Pause), new SetPaused(pause, ResumeAt: end));
            if (ui.IsFinishing || ui.IsDestroyed) return;
            ui.Tell(ScreenHost.DisplayRefusal(reply) ?? string.Format(ui.GetString(reply.IsOk() ? Resource.String.pair_command_done : Resource.String.pair_command_unknown),
                ClientText.Get(ClientKey.AllPairs), pause ? ClientText.Get(ClientKey.PauseSync) : resume), !reply.IsOk(), ui.IsSettings);
        });
    }

    /// <summary>The switch for one saved choice: it can be used while it shows the saved choice, not while that is read or saved. <paramref name="run"/> reports a failure to the user.</summary>
    internal static MaterialSwitch DeviceSwitch(global::Android.Content.Context context, ClientKey label, Func<Task<bool>> read, Func<bool, Task> save, Action<Func<Task>> run)
    {
        var choice = new MaterialSwitch(context) { Text = ClientText.Get(label), Enabled = false };
        var saved = choice.Checked;
        async Task Show()
        {
            saved = await read();
            choice.Checked = saved;
            choice.JumpDrawablesToCurrentState();
            choice.Enabled = true;
        }
        choice.CheckedChange += (_, e) =>
        {
            var chosen = e.IsChecked;
            if (chosen == saved) return; // the saved choice is shown, not picked
            choice.Enabled = false;
            run(async () =>
            {
                try
                {
                    await save(chosen);
                    saved = chosen;
                }
                finally
                {
                    choice.Checked = saved;
                    choice.Enabled = true;
                }
            });
        };
        run(Show);
        return choice;
    }

    private LinearLayout Section(string title) => SettingsCard.Card(ui, title).FindViewById<LinearLayout>(Resource.Id.card_body)!;

    // The facts of the account card of Windows, a line for each.
    private string Facts(AccountInfo account, bool connected, int? pairs)
    {
        var unknown = ClientText.Get(ClientKey.Unavailable);
        (ClientKey Name, string Value)[] facts = [(ClientKey.StatusTab, connected ? ClientText.Get(ClientKey.AccountConfigured) : unknown),
            (ClientKey.AccountPairCount, pairs?.ToString(CultureInfo.CurrentCulture) ?? unknown),
            (ClientKey.AccountStorage, ClientText.FormatSpace(ClientKey.AccountStorageFormat, account.UsedBytes, account.TotalBytes)), (ClientKey.AccountPlan, account.AccountType ?? unknown)];
        return string.Join(Environment.NewLine, facts.Select(f => string.Format(ui.GetString(Resource.String.pair_action), ClientText.Get(f.Name), f.Value)));
    }

    private void Account(LinearLayout accounts, AccountInfo account, bool connected, int? pairs, Func<Task> refresh, CancellationToken token)
    {
        var name = AccountName.Readable(account);
        var row = SettingsCard.Row(accounts, name, Facts(account, connected, pairs));
        var menuButton = (ImageButton)ui.LayoutInflater.Inflate(Resource.Layout.row_overflow, ListRow.Trailing(row), false)!;
        menuButton.Id = Resource.Id.account_menu;
        ListRow.Trailing(row).AddView(menuButton);
        var action = string.Format(ui.GetString(Resource.String.disconnect_account), name);
        menuButton.ContentDescription = string.Format(ui.GetString(Resource.String.pair_action), name, ui.GetString(Resource.String.row_options));
        menuButton.Click += (_, _) =>
        {
            var popup = ChoiceMenu.Sheet(ui, name);
            ChoiceMenu.Add(popup, ClientText.Get(ClientKey.RefreshAccount), GlyphPaths.Refresh, () => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.RefreshAccount)); ui.Run(refresh, token); });
            ChoiceMenu.AddCopy(popup, ui, ClientText.Format(ClientKey.CopyConnectionId, account.Id), account.Id);
            if (connected) ChoiceMenu.AddLink(popup, ui, ClientKey.ManageDropbox, DropboxFolderLink.Account);
            if (connected) ChoiceMenu.Add(popup, action, GlyphPaths.Discard, () =>
            {
                var disconnect = ClientText.Get(ClientKey.DisconnectAction);
                DetailSheet.Confirmation(ui).SetTitle(disconnect).SetMessage(name)
                    .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { })
                    .SetPositiveButton(disconnect, (_, _) => ui.Run(async () => {
                        try { Change(await ui.Host.Request(ScreenHost.Method(CommandKeys.AccountsDisconnect), new AccountId(account.Id))); }
                        // The host drops what it downloaded also when the call ends early.
                        finally { Main.Shown?.Disconnected(account.Id); }
                    })).Show();
            });
            popup.Show();
        };
    }

    private void Change(ApiResult? result)
    {
        if (result == null) return;
        if (ui.IsDestroyed || ui.IsFinishing) return;
        if (!result.IsOk()) pendingAccountFailure = ScreenHost.Failure(result);
        if (ui.IsSettings && visible != null) Show();
    }
}
