using System.Threading.Tasks;
using global::Android.App;
using global::Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

public sealed partial class Main
{
    /// <summary>Application composition supplies the same bin used by the file writer.</summary>
    public static PrivateBin Bin { private get; set; }

    private void ShowSettings()
    {
        StartPage("Settings");
        var settings = page;
        var mobile = new CheckBox(this) { Text = "Allow sync on mobile data", Checked = NetworkPolicy.AllowsMobileData(this) };
        mobile.CheckedChange += (_, e) => NetworkPolicy.SetMobileData(this, e.IsChecked);
        page.AddView(mobile);
        Label("App-private bin");
        var size = Label("");
        if (Bin != null) {
            var bin = Bin;
            async Task ReadSize()
            {
                var bytes = await Task.Run(() => bin.SizeAsync(lifetime.Token));
                if (page == settings) size.Text = $"{bytes:N0} bytes";
            }
            Run(ReadSize);
            Button("Empty bin", () => new AlertDialog.Builder(this).SetTitle("Empty bin?")
                .SetMessage("All versions in the app-private bin will be permanently removed.")
                .SetNegativeButton("Cancel", (_, _) => { }).SetPositiveButton("Empty", (_, _) => Run(async () => {
                    await Task.Run(() => bin.EmptyAsync(lifetime.Token));
                    await ReadSize();
                })).Show());
        } else size.Text = "Bin unavailable";
        Label("Dropbox accounts");
        Button("Connect Dropbox account", () => Run(async () => { await Call("account.connect", new Empty()); if (page == settings) ShowSettings(); }));
        Run(async () => {
            var accounts = Value<AccountInfo[]>(await Call("account.list", new AccountList()));
            if (page != settings) return;
            foreach (var account in accounts) Button($"Disconnect {account.DisplayName ?? account.Id}", () =>
                new AlertDialog.Builder(this).SetMessage("Disconnect this Dropbox account?")
                    .SetNegativeButton("Cancel", (_, _) => { }).SetPositiveButton("Disconnect", (_, _) => Run(async () => {
                        await Call("account.disconnect", new AccountId(account.Id));
                        if (page == settings) ShowSettings();
                    })).Show());
        });
    }
}
