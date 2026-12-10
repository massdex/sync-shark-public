using Android.App;
using Android.OS;
using Android.Views.Inspectors;
using Android.Widget;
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
        CheckDraft(folder);
        await world.Start();
        await world.Settle();
        var cloud = world.Accounts[id];
        string remote = PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name);
        Check.Require((await cloud.ReadOneAsync(remote, default)).Facts != null, "First sync never uploaded");
        await world.Call("pair.setPaused", new SetPaused(true, id));
        var pair = world.Definition(id);
        Check.Require(pair.Rules.FirstSynced && Pair.ShowFirstSyncChoices(pair, true) && !Pair.ShowFirstSyncChoices(pair, false),
            "Completed pairs need first-sync choices only when confirming roots");
        Check.Require(Pair.RootAction(pair,pair) == Resource.String.editor_change_dropbox, "Completed pair cannot change roots");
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
    private static void CheckDraft(string path)
    {
        var draft = new FolderDraft(); var index=FolderDraft.Index([new Exclusion(path,Kept.Remote)]); draft.Load(index.States,index.Below);
        var child=PathNames.Child(path,"nested");
        Check.Require(Pair.Displayed(draft,path,true)==FolderStateChange.NotSynced &&
            Pair.Displayed(draft,child,false)==FolderStateChange.DropboxOnly,"Appeared or inherited saved outcome missing");
        draft.Stage(path,FolderStateChange.PcOnly);
        Check.Require(Pair.Displayed(draft,child,false)==FolderStateChange.PcOnly,"Child did not show the staged parent outcome");
        draft.Stage(path,FolderStateChange.Synced,true);
        Check.Require(Pair.Displayed(draft,path,true)==FolderStateChange.Synced && Pair.Displayed(draft,child,false)==FolderStateChange.Synced,"Staging did not override the stored outcome");
    }

    internal static async Task Editor(Instrumentation runner,Main main,CancellationToken ct)
    {
        var editor = new Pair(main);
        using var disk = new TestStorage(main);
        using var create = new Bundle();
        const string name="draft pair",remote="/nested/root",account="fixture account";
        create.PutString("name",name); create.PutString("local",disk.Root); create.PutString("remote",remote); create.PutString("account",account);
        create.PutStringArray("local.picks",[disk.Root]); create.PutStringArray("remote.picks",[remote]);
        try {
            await Open(runner,editor,create,null,ct);
            var summary=await CancelSave(runner,editor,ct);
            foreach (var value in new[]{main.GetString(Resource.String.pair_name),name,main.GetString(Resource.String.editor_phone_folder),disk.Root,
                main.GetString(Resource.String.editor_dropbox_folder),remote,ClientText.Get(ClientKey.Account),account,main.GetString(Resource.String.editor_first_sync),
                FirstSyncChoice.DiffersText(FirstSyncChoice.DefaultDiffers,main.GetString(Resource.String.editor_phone)),FirstSyncChoice.OneSideText(FirstSyncChoice.DefaultOneSide)})
                Check.Require(summary.Contains(value,StringComparison.Ordinal),"Create summary missing " + value);
            using var after = new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
            foreach(var key in new[]{"name","local","remote","account"}) Check.Require(after.GetString(key)==create.GetString(key),"Cancel lost " + key);
            var pairs=await main.Host.Rows<PairInfo>("pair.list",afterId=>new PageFrom(afterId,DefinitionOnly:true));
            Check.Require(pairs.Select(p=>p.Definition.Id).SequenceEqual(["pair"]),"Cancel changed the saved pairs");
            await CancelExclusion(runner,main,editor,ct);
        } finally { runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_settings;main.Navigation.SelectedItemId=Resource.Id.tab_pairs;}); }
    }

    private static Task Open(Instrumentation runner,Pair editor,Bundle state,string? id,CancellationToken ct)
    {
        Task work=Task.CompletedTask; runner.RunOnMainSync(()=>work=editor.Open(state,id,null)); return work.WaitAsync(ct);
    }

    private static async Task<string> CancelSave(Instrumentation runner,Pair editor,CancellationToken ct)
    {
        Task<bool>? save=null; string? message=null;
        runner.RunOnMainSync(()=>save=editor.Save());
        while(message==null) {
            ct.ThrowIfCancellationRequested();
            runner.WaitForIdleSync();
            runner.RunOnMainSync(()=>{
                var text=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message)).LastOrDefault(t=>t?.IsShown==true);
                if(text!=null) { message=text.Text; ScreensTests.ClickDialog(global::Android.Resource.Id.Button2); }
            });
            if(message==null && save!.IsCompleted) throw new InvalidOperationException("Save finished before confirmation: " + await save);
            await Task.Yield();
        }
        Check.Require(!await save!.WaitAsync(ct),"Cancel reported Save completed"); return message;
    }

    private static async Task CancelExclusion(Instrumentation runner,Main main,Pair editor,CancellationToken ct)
    {
        const string id="pair",path="staged-folder";
        using var staged=new Bundle(); using var row=new Bundle();
        row.PutString("state",FolderStateChange.NotSynced); staged.PutStringArray("paths",[path]); staged.PutBundle("folder:"+path,row);
        await Open(runner,editor,staged,id,ct);
        var preview=await CancelSave(runner,editor,ct);
        Check.Require(preview.Contains(path) && preview.Contains(FolderChangeText.StateName(FolderStateChange.NotSynced,main.GetString(Resource.String.editor_phone))),"Wrong exclusion preview");
        var pair=ScreenHost.Value<PairInfo>(await main.Host.Call("pair.get",new PairId(id))).Definition;
        Check.Require(pair.Rules.Exclusions.All(r=>r.Path!=path),"Cancel saved the proposed exclusion");
        using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(after.GetStringArray("paths")!.Contains(path),"Cancel discarded staged changes");
    }
}
