using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.TextField;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using SettingsParser = SyncShark.Core.Contracts.SettingsParser;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using StatusIconStyle = SyncShark.Core.Contracts.StatusIconStyle;

namespace SyncShark.Android.Screens;

/// <summary>Device preferences and provider connections for the Settings destination.</summary>
internal sealed class Settings(Main ui)
{
    private string? pendingAccountFailure;
    private CancellationTokenSource? visible;
    private readonly SettingsCopy backup = new(ui);
    internal bool NeedsRefresh { get; set; }

    internal void Stop()
    {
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
        ShowServiceSettings();
        ShowBin(token);
        ShowBackup();
        new AppUpdates(ui, Section(ClientText.Get(ClientKey.UpdatesTitle)), token).Show();
        var diagnostics = Section(ClientText.Get(ClientKey.DiagnosticsTitle));
        SettingsCard.Row(diagnostics, ui.GetString(Resource.String.health_title), null, GlyphPaths.Next, () => HealthActivity.Open(ui));
        SettingsCard.Row(diagnostics, ClientText.Get(ClientKey.ExportDiagnostics), null, GlyphPaths.Next, () => ui.Run(() => Diagnostics.Share(ui, token), token));
        ui.Run(() => ShowAccounts(page, accounts, connect, token), token);
    }

    private async Task ShowAccounts(LinearLayout page, LinearLayout accounts, View connect, CancellationToken token)
    {
        AccountInfo[]? rows = null;
        try
        {
            rows = ScreenHost.Value<AccountInfo[]>(await new ScreenHost(token).Call(ScreenHost.Method(nameof(AccountList)), new AccountList()));
        }
        finally
        {
            if (!token.IsCancellationRequested) HealthChecks.AccountsChecked(rows);
        }
        if (token.IsCancellationRequested || ui.Page != page) return;
        if (rows.Length == 0) SettingsCard.Note(accounts, ui.GetString(Resource.String.no_accounts));
        else SettingsCard.Say(connect, ClientText.Get(ClientKey.ConnectAnotherAccount), null, GlyphPaths.Add);
        foreach (var account in rows) Account(accounts, account, token);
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

    private void ShowBin(CancellationToken token)
    {
        var name = ui.GetString(Resource.String.bin_title);
        var card = Section(name);
        var about = ClientText.Format(ClientKey.BinRecovery, DeviceWords.Device);
        SettingsCard.Note(card, string.Join(' ', about, ClientText.Get(ClientKey.BinWhenFull), ui.GetString(Resource.String.bin_uninstall)));
        if (Main.BinSize is not {} measure)
        {
            SettingsCard.Note(card, ui.GetString(Resource.String.bin_unavailable));
            ShowBinDays(card, name, token);
            return;
        }
        var see = ClientText.Get(ClientKey.SeeBinSize);
        View size = null!;
        async Task ReadSize()
        {
            var bytes = await Task.Run(() => measure(token), token);
            if (!token.IsCancellationRequested) SettingsCard.Say(size, see, ClientText.Format(ClientKey.BinBytes, ClientText.FormatSize((ulong)bytes)), null);
        }
        size = SettingsCard.Row(card, see, null, GlyphPaths.Refresh, () => ui.Run(ReadSize, token));
        ShowBinDays(card, name, token);
        var host = new ScreenHost(token);
        var method = ScreenHost.Method(CommandKeys.BinEmpty);
        var empty = DetailSheet.Styled(ui, ClientText.Get(ClientKey.EmptyBinNow), Resource.Attribute.shellDangerAction);
        empty.Icon = ActivityIcon.Sign(ui, GlyphPaths.Discard);
        empty.Click += (_, _) =>
        {
            var question = DetailSheet.Confirmation(ui).SetTitle(Resource.String.empty_question).SetMessage(ClientText.Get(ClientKey.EmptyBinWarning));
            var gone = new TextView(ui) { Text = about };
            gone.SetTextAppearance(Resource.Style.RowText);
            gone.SetPadding(0, ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap), 0, 0);
            question.SetView(gone).SetPositiveButton(ClientText.Get(ClientKey.EmptyBinNow), (_, _) => ui.Run(async () =>
                {
                    token.ThrowIfCancellationRequested();
                    try { await host.Call(method, new EmptyBin(Preview: false)); }
                    finally { await ReadSize(); }
                }, token), danger: true)
                .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Show();
        };
        card.AddView(empty, ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
    }

    // The row can be used once it shows the saved number.
    private void ShowBinDays(LinearLayout card, string bin, CancellationToken token)
    {
        var title = ClientText.Get(ClientKey.BinDays);
        var days = 0;
        View row = null!;
        row = SettingsCard.Row(card, title, null, GlyphPaths.Next, () => AskBinDays(bin, days, Show, token));
        row.Enabled = false;
        void Show(int saved)
        {
            days = saved;
            SettingsCard.Say(row, title, saved.ToString(CultureInfo.CurrentCulture), GlyphPaths.Next);
            row.Enabled = true;
        }
        ui.Run(async () =>
        {
            if (await Appearance.Saved() is { } saved && !token.IsCancellationRequested) Show(saved.TrimDays(SettingsParser.Load()));
        }, token);
    }

    // A number that cannot be saved changes nothing: the row keeps the saved one, and the page says why.
    private void AskBinDays(string bin, int days, Action<int> saved, CancellationToken token)
    {
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        var field = EditorInput.Add(ui, form, ClientText.Get(ClientKey.BinDays), days.ToString(CultureInfo.InvariantCulture));
        field.InputType = global::Android.Text.InputTypes.ClassNumber;
        var chosen = days;
        var sheet = DetailSheet.Confirmation(ui).SetTitle(bin).SetView(form)
            .SetPositiveButton(ClientText.Get(ClientKey.Save), (_, _) => ui.Run(async () =>
            {
                await Appearance.Send(new HostSettings(RecycleBinTrimDays: chosen));
                saved(chosen);
            }, token))
            .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Dialog;
        var save = sheet.FindViewById(global::Android.Resource.Id.Button1)!;
        var box = (TextInputLayout)form.GetChildAt(0)!;
        field.TextChanged += (_, _) =>
        {
            save.Enabled = int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out chosen) && chosen > 0;
            box.Error = save.Enabled ? null : ClientText.Get(ClientKey.BinDaysInvalid);
        };
        sheet.Show();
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
            ui.Message(ScreenHost.DisplayRefusal(reply) ?? string.Format(ui.GetString(reply.IsOk() ? Resource.String.pair_command_done : Resource.String.pair_command_unknown),
                ClientText.Get(ClientKey.AllPairs), pause ? ClientText.Get(ClientKey.PauseSync) : resume));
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
    private string Facts(AccountInfo account)
    {
        var unknown = ClientText.Get(ClientKey.Unavailable);
        (ClientKey Name, string Value)[] facts = [(ClientKey.StatusTab, ClientText.Get(ClientKey.AccountConfigured)),
            (ClientKey.AccountPairCount, ui.Snapshot.Items?.Count(p => p.Definition.ConnectionId == account.Id).ToString(CultureInfo.CurrentCulture) ?? unknown),
            (ClientKey.AccountStorage, ClientText.FormatSpace(ClientKey.AccountStorageFormat, account.UsedBytes, account.TotalBytes)), (ClientKey.AccountPlan, account.AccountType ?? unknown)];
        return string.Join(Environment.NewLine, facts.Select(f => string.Format(ui.GetString(Resource.String.pair_action), ClientText.Get(f.Name), f.Value)));
    }

    private void Account(LinearLayout accounts, AccountInfo account, CancellationToken token)
    {
        var name = AccountName.Readable(account);
        var row = SettingsCard.Row(accounts, name, Facts(account));
        var menuButton = (ImageButton)ui.LayoutInflater.Inflate(Resource.Layout.row_overflow, ListRow.Trailing(row), false)!;
        menuButton.Id = Resource.Id.account_menu;
        ListRow.Trailing(row).AddView(menuButton);
        var action = string.Format(ui.GetString(Resource.String.disconnect_account), name);
        menuButton.ContentDescription = string.Format(ui.GetString(Resource.String.pair_action), name, ui.GetString(Resource.String.row_options));
        async Task Refresh()
        {
            var read = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call(ScreenHost.Method(nameof(AccountList)), new AccountList(account.Id)));
            if (token.IsCancellationRequested) return;
            if (read is [var now] && AccountName.Readable(now) == name) SettingsCard.Say(row, name, Facts(now), null);
            else Show(); // The account is gone or has another name, which every action of its menu says.
        }
        menuButton.Click += (_, _) =>
        {
            var popup = ChoiceMenu.Popup(menuButton, name);
            ChoiceMenu.Add(popup, ClientText.Get(ClientKey.RefreshAccount), GlyphPaths.Refresh, () => ui.Run(Refresh, token));
            ChoiceMenu.AddCopy(popup, ui, ClientText.Format(ClientKey.CopyConnectionId, account.Id), account.Id);
            ChoiceMenu.AddLink(popup, ui, ClientKey.ManageDropbox, DropboxFolderLink.Account);
            ChoiceMenu.Add(popup, action, GlyphPaths.Discard, () =>
            {
                var disconnect = ClientText.Get(ClientKey.DisconnectAction);
                DetailSheet.Confirmation(ui).SetTitle(disconnect).SetMessage(name)
                    .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { })
                    .SetPositiveButton(disconnect, (_, _) => ui.Run(async () => Change(await ui.Host.Request(
                        ScreenHost.Method(CommandKeys.AccountsDisconnect), new AccountId(account.Id))))).Show();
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
