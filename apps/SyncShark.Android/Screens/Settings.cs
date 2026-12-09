using System.Threading.Tasks;
using global::Android.App;
using global::Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed class Settings(SettingsActivity ui)
{
    internal void Show()
    {
        ui.StartPage(ui.GetString(Resource.String.settings));
        var page = ui.Page;
        ui.Label(ui.GetString(Resource.String.dropbox_accounts));
        var accounts = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        page.AddView(accounts);
        ui.Button(ui.GetString(Resource.String.connect_dropbox_account), () => ui.Run(() => Change(ScreenHost.Method(CommandKeys.AccountsConnect), new Empty())));
        ui.Label(ui.GetString(Resource.String.network_heading));
        var mobile = new Switch(ui) { Text = ui.GetString(Resource.String.allow_sync_on_mobile_data), Checked = NetworkPolicy.AllowsMobileData(ui) };
        mobile.CheckedChange += (_, e) => NetworkPolicy.SetMobileData(ui, e.IsChecked);
        page.AddView(mobile);
        ui.Label(ui.GetString(Resource.String.app_private_bin));
        var size = ui.Label(ui.GetString(Resource.String.bin_unavailable));
        if (Main.Bin is {} bin) {
            async Task ReadSize() {
                var bytes = await Task.Run(() => bin.SizeAsync(ui.Token));
                if (ui.Page == page) size.Text = string.Format(ui.GetString(Resource.String.bin_bytes), bytes);
            }
            ui.Run(ReadSize);
            ui.Button(ui.GetString(Resource.String.empty_bin), () => new AlertDialog.Builder(ui).SetTitle(Resource.String.empty_question)
                .SetMessage(Resource.String.empty_warning).SetNegativeButton(Resource.String.cancel, (_, _) => { })
                .SetPositiveButton(Resource.String.empty, (_, _) => ui.Run(async () => { await Task.Run(() => bin.EmptyAsync(ui.Token)); await ReadSize(); })).Show());
        }
        ui.Run(async () => {
            var rows = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call(ScreenHost.Method(nameof(AccountList)), new AccountList()));
            if (ui.Page != page) return;
            if (rows.Length == 0) ui.Label(ui.GetString(Resource.String.no_accounts), accounts);
            foreach (var account in rows) {
                var name = AccountName.Readable(account);
                ui.Label(string.Format(ui.GetString(Resource.String.connected_account), name), accounts);
                var remove = new Button(ui) { Text = string.Format(ui.GetString(Resource.String.disconnect_account), name) };
                accounts.AddView(remove);
                remove.Click += (_, _) => new AlertDialog.Builder(ui).SetTitle(name).SetMessage(Resource.String.disconnect_question)
                    .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(Resource.String.disconnect, (_, _) =>
                        ui.Run(() => Change(ScreenHost.Method(CommandKeys.AccountsDisconnect), new AccountId(account.Id)))).Show();
            }
        });
    }

    private async Task Change<T>(string method, T input)
    {
        var result = await ui.Host.Request(method, input);
        if (ui.IsDestroyed || ui.IsFinishing) return;
        Show();
        if (!result.IsOk()) ui.Message(string.Format(ui.GetString(Resource.String.account_outcome), result.Status,
            ScreenHost.DisplayRefusal(result) ?? ui.GetString(Resource.String.request_not_completed)));
    }
}
