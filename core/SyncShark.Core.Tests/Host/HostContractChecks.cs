using SyncShark.Cli.Shared;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Host;
using Server = SyncShark.Host.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostContractChecks
{
    // No installed store, pipe or credentials. Conditional open precedes serving, then startup.
    internal sealed class Fixture : IAsyncDisposable
    {
        public readonly DirectoryInfo Folder = Directory.CreateTempSubdirectory();
        public readonly FakeDropbox Cloud = new(TimeProvider.System);
        public readonly Server Host;
        public Commands Commands { get; set; } = new();
        public bool Stopping { get; private set; }
        public int Providers { get; private set; }
        public string PathToStore => Path.Combine(Folder.FullName, ResourceNames.DatabaseFile);
        public Fixture(Func<FakeDropbox, IRemoteReader>? reader = null) => Host = new Server(_ => { Providers++; return (reader?.Invoke(Cloud) ?? Cloud, Cloud); });
        public async Task Start()
        {
            Db? db = null;
            string? refusal = null;
            try { if (File.Exists(PathToStore)) db = await Db.OpenAsync(PathToStore, default); }
            catch (InvalidDataException e) { refusal = e.Message; }
            Host.Attach(db, refusal, PathToStore, Path.Combine(Folder.FullName, ResourceNames.LogsFolder), () => Stopping = true);
            if (refusal == null) await Host.StartAsync(default);
        }
        public async Task<string> Call(int expected, params string[] args)
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            var result = await Commands.ExecuteAsync(args, Host, output, error, default);
            if (error.ToString().Trim() == "NOT IMPLEMENTED") throw new NotImplementedException(string.Join(' ', args));
            Check.Require(result == expected, $"{string.Join(' ', args)} returned {result}: {error}");
            return output.ToString() + error.ToString();
        }
        public async Task<PairDef> Add(string name)
        {
            var pc = Folder.CreateSubdirectory(name).FullName; Cloud.User.CreateFolder("/" + name);
            await Call(0, "pairs", "add", "--name", name, "--path", "/" + name, "--local", pc, "--account", "account", "--first-sync", "pc");
            return (await Host.Store!.Pairs.ListAsync(default)).Single(p => p.Name == name);
        }
        public async ValueTask DisposeAsync()
        {
            IReadOnlyList<PairDef> pairs;
            try { pairs = await Host.List(default); }
            finally { await Host.StopAsync(default); }
            var folder = SyncRoot.Physical(Folder.FullName);
            foreach (var pair in pairs)
                if (PathNames.RelativeUnderLocalRoot(folder, SyncRoot.Physical(pair.LocalRoot)) != null && SyncRoot.Binding(pair) == true)
                    CloudFiles.Unregister(pair.Id);
            Folder.Delete(true);
        }
    }

    public static async Task Run()
    {
        await using (var fresh = new Fixture()) {
            await fresh.Start();
            foreach (var args in new[] {new[] {"status"}, new[] {"pairs", "list"}})
                Check.Require((await fresh.Call(0, args)).Contains(Text.Get(TextKey.NoPairsYet)) && !File.Exists(fresh.PathToStore), "Fresh read created a store");
            await fresh.Call(0, "host", "start"); await fresh.Call(0, "pause");
            var pair = await fresh.Add("First"); Check.Require(File.Exists(fresh.PathToStore) && pair.Roots != null && pair.FirstSyncPolicy == FirstRunPolicy.LocalWins, "First add did not create and bind the pair");
            await fresh.Call(2, "repair", "--pair", "unknown"); await fresh.Call(2, "repair", "--pair", pair.Id);
            await fresh.Call(0, "pairs", "disable", "--pair", pair.Id); await fresh.Call(0, "resume");
            Check.Require((await fresh.Call(2, "repair", "--pair", pair.Id)).Contains(Text.Get(TextKey.PairDisabled, (TextArg.Pair, pair.Id))), "Disabled pair repair not refused");
            await fresh.Call(0, "pairs", "remove", "--pair", pair.Id);
            Check.Require(Directory.Exists(pair.LocalRoot) && (await fresh.Host.Store!.Pairs.ListAsync(default)).Count == 0, "Removal affected user files or retained the pair");
            await fresh.Call(0, "host", "stop"); Check.Require(fresh.Stopping, "Stop did not cancel intake");
        }
        await using var refused = new Fixture();
        using (var source = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = refused.PathToStore, Pooling = false }.ToString())) {
            source.Open(); using var command = source.CreateCommand();
            command.CommandText = "PRAGMA user_version=99"; command.ExecuteNonQuery();
        }
        await refused.Start();
        var status = await refused.Call(0, "status");
        Check.Require(status.Contains(Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, "99"))) && await refused.Call(1, "pairs", "list") == status, "Failed store open must serve only the refusal");
        await refused.Call(0, "host", "stop"); Check.Require(refused.Stopping, "Failed store open must allow stop");
    }
}
