#nullable enable
using System;
using System.IO;
using Android.App;
using Android.Runtime;
using SyncShark.Android.Account;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Core.Contracts;
using SyncShark.Dropbox;
using SyncShark.Host;
using Runner = SyncShark.Host.Host;

namespace SyncShark.Android;

/// <summary>Connects the shared engine to the phone's storage, account and service.</summary>
[Application]
public sealed class AndroidApplication(IntPtr handle, JniHandleOwnership ownership) : Application(handle, ownership), ILog
{
    public override void OnCreate()
    {
        base.OnCreate();
        RegisterActivityLifecycleCallbacks(new Update.UpdateForeground());
        var settings = SettingsParser.Load();
        var local = new LocalWrites(this, settings);
        Main.BinSize = local.Bin.SizeAsync;
        Main.RetentionDays = settings.LogRetentionDays;
        var root = FolderAccess.DataRoot(this);
        var api = new DropboxApi(DropboxHttp.CreateClient(settings), settings.Clock, settings, this);
        var commands = new Commands(Path.Combine(root, ResourceNames.ProductFolder), api,
            new TokenStore(this).Open(), new SignInBrowser(this));
        SyncService.CreateHost = async (stop, ct) => {
            var host = new Runner(id => commands.ProviderFor(id, ct), local, (_, store) => new ChangeObserver(store, settings, local));
            await host.AttachAsync(root, stop, ct);
            return (host, new HostApi(host, commands));
        };
    }

    void ILog.Line(string text) => Console.Error.WriteLine(text);
}
