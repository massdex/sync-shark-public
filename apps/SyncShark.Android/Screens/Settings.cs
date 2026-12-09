using System.Threading.Tasks;
using global::Android.App;
using global::Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

internal sealed class Settings(SettingsActivity ui)
{
    internal void Show()
    {
        ui.StartPage(ui.GetString(Resource.String.settings));
        var settings = ui.Page;
        var mobile = new CheckBox(ui) { Text = ui.GetString(Resource.String.allow_sync_on_mobile_data), Checked = NetworkPolicy.AllowsMobileData(ui) };
        mobile.CheckedChange += (_, e) => NetworkPolicy.SetMobileData(ui, e.IsChecked);
        ui.Page.AddView(mobile);
        ui.Label(ui.GetString(Resource.String.app_private_bin));
        var size = ui.Label(string.Empty);
        if (Main.Bin != null) {
            var bin = Main.Bin;
            async Task ReadSize()
            {
                var bytes = await Task.Run(() => bin.SizeAsync(ui.Token));
                if (ui.Page == settings) size.Text = string.Format(ui.GetString(Resource.String.bin_bytes), bytes);
            }
            ui.Run(ReadSize);
            ui.Button(ui.GetString(Resource.String.empty_bin), () => new AlertDialog.Builder(ui).SetTitle(Resource.String.empty_question)
                .SetMessage(Resource.String.empty_warning)
                .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(Resource.String.empty, (_, _) => ui.Run(async () => {
                    await Task.Run(() => bin.EmptyAsync(ui.Token));
                    await ReadSize();
                })).Show());
        } else size.Text = ui.GetString(Resource.String.bin_unavailable);
        ui.Label(ui.GetString(Resource.String.dropbox_accounts));
        ui.Button(ui.GetString(Resource.String.connect_dropbox_account), () => ui.Run(async () => { await ui.Host.Call("account.connect", new Empty()); if (ui.Page == settings) Show(); }));
        ui.Run(async () => {
            var accounts = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call("account.list", new AccountList()));
            if (ui.Page != settings) return;
            foreach (var account in accounts) ui.Button(string.Format(ui.GetString(Resource.String.disconnect_account), account.DisplayName ?? account.Id), () =>
                new AlertDialog.Builder(ui).SetMessage(Resource.String.disconnect_question)
                    .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(Resource.String.disconnect, (_, _) => ui.Run(async () => {
                        await ui.Host.Call("account.disconnect", new AccountId(account.Id));
                        if (ui.Page == settings) Show();
                    })).Show());
        });
    }
}
