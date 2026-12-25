using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Dropbox;
using SyncShark.Host;
using System.Text.Json;

namespace SyncShark.Android.Tests;

/// <summary>Runs an isolated in-process host over the Android adapters and synthetic Dropbox accounts.</summary>
internal sealed class TestHost(Context context, string? key = null) : IAsyncDisposable, ILog, SignIn.IAuthorizer
{
    internal readonly TestStorage Disk = new(context, key);
    internal readonly Dictionary<string, FakeDropbox> Accounts = [];
    private readonly HttpClient http = new();
    private global::SyncShark.Host.Host? host;
    private HostApi api = null!;
    internal (global::SyncShark.Host.Host Host, HostApi Api) ServiceEndpoint => (host!, api);
    internal Db Store { get; private set; } = null!;
    internal ChangeObserver? Observer { get; private set; }
    internal string Parent => Path.Combine(Disk.Root, "Parent");
    private string Database => Path.Combine(Disk.State, "fixture.db");
    internal string DownloadNotes => ResourceNames.DownloadNotes(Database);
    internal PairDef Definition(string id) => Store.Pairs.Find(id) ?? throw new InvalidDataException(id);
    public void Line(string text) => global::Android.Util.Log.Info("SyncTests", text);
    public Task<(string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId, IReadOnlyList<string> Scopes)> AuthorizeAsync(DropboxApi api, CancellationToken ct) => throw new NotSupportedException();
    internal async Task Open(Func<ILocalObserver, ILocalObserver>? wrap = null, Func<string, (IRemoteReader, IRemoteWriter)>? provider = null, ILocalFiles? local = null)
    {
        var files = Disk.Files;
        files.DownloadNotes = DownloadNotes;
        var settings = SettingsParser.Load();
        Store = await Db.OpenAsync(Database, files, default);
        host = new(id => {
            var (reader, writer) = provider?.Invoke(id) ?? (Accounts[id], Accounts[id]);
            return Task.FromResult<(IRemoteReader, IRemoteWriter, IAccountFiles?)>((reader, writer, null));
        }, local ?? files, (_, store) => { Observer = new(store, settings, files); return wrap?.Invoke(Observer) ?? Observer; });
        host.Attach(Store, null, Database, Disk.State, () => { });
        var credentials = new CredentialStore(_ => null, (_, _) => throw new NotSupportedException(), _ => throw new NotSupportedException());
        api = new(host, new Commands(Disk.State, new DropboxApi(http, TimeProvider.System, settings, this), credentials, this));
    }
    internal async Task<PairDef> OpenExcluded(string id, string folder)
    {
        await Open();
        await Add(id);
        await Start();
        await Settle();
        await Call("pair.setPaused", new SetPaused(true, id));
        await Save(id, folder, FolderStateChange.NotSynced);
        return Definition(id);
    }
    internal Task Start() => host!.StartAsync(default);
    internal async Task Stop()
    {
        if (host != null) await host.StopAsync(default);
        host = null;
        Observer = null;
    }
    internal async Task<JsonElement> Call<T>(string method, T arguments, string expected = ApiResult.Ok, CancellationToken ct = default)
    {
        var reply = await api.Call(method, arguments, ct);
        Check.Require(reply.Status == expected, $"{method}: {reply.Status} {reply.Reason}");
        return reply.Value is JsonElement json ? json : default;
    }
    internal async Task Add(string id, string remote = "/Parent", FakeDropbox? account = null)
    {
        Directory.CreateDirectory(Parent);
        var cloud = Accounts[id] = account ?? new FakeDropbox(TimeProvider.System);
        cloud.User.CreateFolder(remote);
        var ids = await cloud.RootIdAsync(remote, default);
        var rules = new PairRules([], []) { FirstSyncs = [new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)] };
        await Store.Pairs.AddAsync(Disk.Pair(id, Parent, remote, rules, ids.FolderId, ids.NamespaceId), default);
    }
    internal int RepairCount(string outcome) => Directory.EnumerateFiles(Disk.State, ResourceNames.LogPattern)
        .SelectMany(File.ReadLines).Count(line => line.Contains(nameof(TextKey.StageRepair), StringComparison.Ordinal) &&
            line.EndsWith(LogLine.FieldSeparator + outcome, StringComparison.Ordinal));

    internal async Task Settle()
    {
        using var timeout = new CancellationTokenSource(Check.HangLimit);
        var token = timeout.Token;
        string? previous = null;
        var current = "";
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var signature = new List<string>();
                bool quiet = true;
                var head = Observer?.Head();
                foreach (var (id, cloud) in Accounts)
                {
                    var info = await Call("pair.get", new PairId(id, true), ct: token);
                    var pair = Definition(id);
                    Check.Require(pair.LastError == null, $"{id}: unexpected pair error {pair.LastError}");
                    var cursor = await Store.Observed.RemoteCursorAsync(id, token);
                    var remote = cloud.Snapshot(pair.RemoteRoot).Cursor;
                    quiet &= info.TryGetProperty("phase", out var phase) && phase.GetString() == "Idle" && head != null && Observer!.CaughtUp(id, head) && cursor == remote;
                    await foreach (var dirty in Store.Observed.DirtyKeysAsync(id, token))
                        if (!dirty.Ignored && dirty.NextTryMs != long.MaxValue) quiet = false;
                    signature.Add($"{id} head={head} phase={phase} cursor={cursor}/{remote}");
                }
                signature.Add(string.Join(",", Directory.EnumerateFiles(Disk.State, ResourceNames.LogPattern).Order().Select(file => new FileInfo(file).Length)));
                current = string.Join("; ", signature);
                if (quiet && current == previous && Observer?.Head() == head) return;
                previous = quiet ? current : null;
                await Task.Yield();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw new TimeoutException("Did not settle: " + current); }
    }
    internal async Task Save(string id, string path, string state) => await Call("pair.setExclusion", new SetExclusion(id, [new(path, state)]));
    public async ValueTask DisposeAsync()
    {
        try { await Stop(); } finally { http.Dispose(); Disk.Dispose(); }
    }
}
