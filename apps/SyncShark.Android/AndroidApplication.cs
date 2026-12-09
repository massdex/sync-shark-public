#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Runtime;
using SyncShark.Android.Account;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Core.Contracts;
using SyncShark.Core.Store;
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
        var settings = SettingsParser.Load();
        var local = new LocalWrites(this, settings);
        Main.Bin = local.Bin;
        var root = FolderAccess.DataRoot(this);
        var api = new DropboxApi(DropboxHttp.CreateClient(settings), settings.Clock, settings, this);
        var commands = new Commands(Path.Combine(root, ResourceNames.ProductFolder), api,
            new TokenStore(this).Open(), new SignInBrowser(this));
        SyncService.CreateHost = async (stop, ct) => {
            var host = new Runner(id => commands.ProviderFor(id, ct), local, (_, store) => new ChangeObserver(store, settings));
            await Attach(host, root, local, stop, ct);
            return (host, new HostApi(host, commands));
        };
    }

    private static async Task Attach(Runner host, string root, ILocalFiles local, Action stop, CancellationToken ct)
    {
        var path = ResourceNames.DatabasePath(root);
        Db? existing = null;
        string? refusal = null;
        try {
            if (File.Exists(path)) existing = await Db.OpenAsync(path, local, ct);
        } catch (Exception e) when (e is not (NotImplementedException or OperationCanceledException or OutOfMemoryException)) { refusal = e.Message; }
        host.Attach(existing, refusal, path, ResourceNames.LogDirectory(root), stop);
    }

    void ILog.Line(string text) => Console.Error.WriteLine(text);
}
