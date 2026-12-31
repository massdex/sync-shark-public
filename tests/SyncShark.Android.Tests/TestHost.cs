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
    internal string At(string path) => Path.Combine(Parent, path);
    /// <summary>What stands at this path of the pair now, as a scan finds it.</summary>
    internal LocalSeen Seen(string path) => new(path, LocalInventory.Read(At(path)));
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
        Store = await StageLimit.Run("the store opens", token => Db.OpenAsync(Database, files, token));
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
    /// <summary>Lets no write of the store begin until the work has ended: the store does one at a time, and this one, which changes nothing, is held.</summary>
    internal async Task HoldWrites(Func<Task> work)
    {
        var begun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var free = new ManualResetEventSlim();
        IEnumerable<string> Nobody(CancellationToken token) { begun.SetResult(); free.Wait(token); yield break; }
        var write = StageLimit.Run("held write let go", token => Task.Run(() => Store.Pairs.SetPausedAsync(Nobody(token), true, token)));
        try
        {
            await StageLimit.Run("write held", token => begun.Task.WaitAsync(token));
            await work();
        }
        finally { free.Set(); await write; }
    }
    internal Task Start() => StageLimit.Run("the host starts", token => host!.StartAsync(token));
    internal async Task Stop()
    {
        // The end of a pair's loop takes no token, so the wait for it ends with the limit.
        if (host != null) await StageLimit.Run("the host stops", token => host.StopAsync(token).WaitAsync(token));
        host = null;
        Observer = null;
    }
    /// <summary>The host's answer as it is, for a case that looks at a refusal or a part itself.</summary>
    internal Task<ApiResult> Reply<T>(string method, T arguments, CancellationToken ct = default) =>
        StageLimit.Run(method, limit => {
            var end = ct.CanBeCanceled ? ct : limit;
            // A command that waits for the end of a pair's loop takes no token there, so the wait for it ends by itself.
            return api.Call(method, arguments, end).WaitAsync(end);
        });
    internal async Task<JsonElement> Call<T>(string method, T arguments, string expected = ApiResult.Ok, CancellationToken ct = default)
    {
        var reply = await Reply(method, arguments, ct);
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
        await StageLimit.Run("the store takes the pair", token => Store.Pairs.AddAsync(Disk.Pair(id, Parent, remote, rules, ids.FolderId, ids.NamespaceId), token));
    }
    internal int RepairCount(string outcome) => Directory.EnumerateFiles(Disk.State, ResourceNames.LogPattern)
        .SelectMany(File.ReadLines).Count(line => line.Contains(nameof(TextKey.StageRepair), StringComparison.Ordinal) &&
            line.EndsWith(LogLine.FieldSeparator + outcome, StringComparison.Ordinal));

    /// <summary>Waits until every pair is idle and has caught up, or only the named one: a paused pair is never idle.</summary>
    internal async Task Settle(string? only = null)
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
                string[] ids = only == null ? [.. Accounts.Keys] : [only];
                foreach (var id in ids)
                {
                    var cloud = Accounts[id];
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
        await Stop(); // A host that has not ended still works in these folders, so they stay then.
        http.Dispose(); Disk.Dispose();
    }
}
