using Microsoft.Data.Sqlite;
using SyncShark.Cli.Shared;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Host;
using SyncShark.Import;
using Server = SyncShark.Host.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostContractChecks
{
    // No installed store, pipe or credentials. Import and conditional open precede serving, then startup.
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
            var refusal = await ImportStep.RunAsync(Folder.FullName, default);
            var db = refusal == null && File.Exists(PathToStore) ? await Db.OpenAsync(PathToStore, default) : null;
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
        public async ValueTask DisposeAsync() { try { await Host.StopAsync(default); } finally { Folder.Delete(true); } }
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
        foreach (var valid in new[] {false, true}) {
            await using var f = new Fixture();
            using (var source = new SqliteConnection(new SqliteConnectionStringBuilder {DataSource = Path.Combine(f.Folder.FullName, Importer.SourceFile), Pooling = false}.ToString())) {
                source.Open(); using var sql = source.CreateCommand();
                sql.CommandText = valid ? """
                    PRAGMA user_version=18;
                    CREATE TABLE pair(id INTEGER, pair_id TEXT, def_json TEXT, first_repair_done INTEGER);
                    CREATE TABLE folder(id INTEGER, path TEXT);
                    CREATE TABLE synced_entry(id, pair_id, folder_id, name, dropbox_key_delta, dropbox_path_delta, is_folder, local_id, local_size, local_mtime, dropbox_id, dropbox_hash, keep);
                    INSERT INTO pair VALUES(1,'imported',$pair,1);
                    """ : "PRAGMA user_version=17";
                if (valid) sql.Parameters.AddWithValue("$pair", System.Text.Json.JsonSerializer.Serialize(new {
                    PairId = "imported", Name = "Imported pair", LocalRoot = f.Folder.FullName, DropboxRoot = "/test", ConnectionId = "account",
                    Enabled = false, FirstRun = 0, IgnoreRules = Array.Empty<string>(), Exclusions = Array.Empty<object>() }));
                sql.ExecuteNonQuery();
            }
            await f.Start();
            if (valid) Check.Require(File.Exists(f.PathToStore) && (await f.Call(0,"pairs","list")).Contains("Imported pair"), "Imported store not served");
            else {
                var status = await f.Call(0,"status"); Check.Require(status.Contains("17") && !File.Exists(f.PathToStore), "Refusal not visible or store created");
                Check.Require(await f.Call(1,"pairs","list") == status, "Refused startup served another command");
            }
            await f.Call(0,"host","stop"); Check.Require(f.Stopping, "Import state prevented stop");
        }
    }
}
