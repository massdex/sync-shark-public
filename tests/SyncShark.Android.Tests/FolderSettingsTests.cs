using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Tests;
internal static class FolderSettingsTests
{
    internal static async Task InterruptedSave(TestHost world)
    {
        const string id = "pair", folder = "range", name = "range/item";
        byte[] bytes = [5, 2];
        Directory.CreateDirectory(Path.Combine(world.Parent, folder));
        File.WriteAllBytes(Path.Combine(world.Parent, name), bytes);
        await world.Open();
        await world.Add(new(id, [], null, new Dictionary<string, DeletionRecord>()));
        await world.Start();
        await world.Settle();
        var cloud = world.Accounts[id];
        string remote = PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name);
        Check.Require((await cloud.ReadOneAsync(remote, default)).Facts != null, "First sync never uploaded");
        await world.Call("pair.setPaused", new SetPaused(true, id));
        await world.Save(id, folder, FolderStateChange.DropboxOnly);
        Check.Require(world.Definition(id).Rules.Removals.Any(r => r.Path == folder), "Removal was not pending at restart");
        await world.Stop();
        await world.Open();
        await world.Start();
        await world.Call("pair.setPaused", new SetPaused(false, id));
        await world.Settle();
        Check.Require(!File.Exists(Path.Combine(world.Parent, name)) && world.Definition(id).Rules.Removals.Count == 0, "Pending removal not completed");
        Check.Require(Directory.EnumerateFiles(Path.Combine(world.Disk.State, ResourceNames.RootBinFolder), "item", SearchOption.AllDirectories)
            .Any(file => File.ReadAllBytes(file).SequenceEqual(bytes)), "Displaced bytes missing from bin");
        await world.Save(id, folder, FolderStateChange.Synced);
        await world.Settle();
        Check.Require(File.ReadAllBytes(Path.Combine(world.Parent, name)).SequenceEqual(bytes) && world.Definition(id).Rules.FirstSyncs.Count == 0, "Sync again did not restore version");
    }
}
