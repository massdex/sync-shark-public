using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using SyncShark.Android.Screens;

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
        await world.Add(id);
        CheckDraft(world.Definition(id),folder);
        await world.Start();
        await world.Settle();
        var cloud = world.Accounts[id];
        string remote = PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name);
        Check.Require((await cloud.ReadOneAsync(remote, default)).Facts != null, "First sync never uploaded");
        await world.Call("pair.setPaused", new SetPaused(true, id));
        var pair = world.Definition(id);
        Check.Require(!PairDraft.AccountEditable(pair,false), "Completed pair offered a root change");
        await world.Call("pair.setExclusion",new SetExclusion(id,[new(folder,FolderStateChange.DropboxOnly)],Preview:true));
        Check.Require(world.Definition(id).Rules.Exclusions.Count == 0 && File.Exists(Path.Combine(world.Parent,name)), "Preview applied a change without confirmation");
        await world.Save(id, folder, FolderStateChange.DropboxOnly);
        Check.Require(world.Definition(id).RemoteRoot == pair.RemoteRoot,"Exclusion moved the Dropbox root");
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
    private static void CheckDraft(PairDef pair,string path)
    {
        Check.Require(PairDraft.AccountEditable(pair,false) && !PairDraft.AccountEditable(pair,true),"Root change ignored unrelated edits");
        var draft = new FolderDraft(); draft.Stage(path,FolderStateChange.PcOnly);
        Check.Require(ExclusionTree.Outcome(draft,path,false) == FolderStateChange.PcOnly &&
            ExclusionTree.Outcome(draft,PathNames.Child(path,"nested"),false) == FolderStateChange.PcOnly,"Trees lost the inherited staged outcome");
        Check.Require(pair.Rules.Exclusions.Count == 0,"Staging mutated the saved pair");
    }
}
