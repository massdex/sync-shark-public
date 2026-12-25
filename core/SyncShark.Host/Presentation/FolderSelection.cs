using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>The independent subtree choices of one editor, kept by address even when a tree is collapsed.</summary>
public sealed class FolderSelection
{
    private readonly Dictionary<string,bool> local = new(PathNames.Comparer), remote = new(PathNames.Comparer);
    private readonly Dictionary<string,HashSet<string>> mixed=new();
    private Dictionary<string,bool> Choices(string side) => side == OptionKeys.LocalValue ? local : remote;
    /// <summary>The address on one side of a path relative to its root.</summary>
    public static string Child(string side,string root,string path) => side == OptionKeys.LocalValue ? Path.Combine(root,path.Replace('/',Path.DirectorySeparatorChar)) : path.Length == 0 ? root : PathNames.RootedDropboxPath(root,path);
    /// <summary>The path of an address relative to its root, "" for the root itself, or null outside it.</summary>
    public static string? Relative(string side,string root,string address) => root.Length == 0 ? null : (side == OptionKeys.LocalValue ? PathNames.SameSpelling(root,address) : PathNames.Same(root,address)) ? "" : side == OptionKeys.LocalValue ? PathNames.RelativeUnderLocalRoot(root,address) : PathNames.RelativeUnderDropboxRoot(PathNames.TrimDropboxRoot(root),address);
    private static string? Parent(string side,string address) => side == OptionKeys.LocalValue ? Path.GetDirectoryName(address) : address == "/" ? null : PathNames.Parent(address) is {Length:>0} parent ? parent : "/";
    /// <summary>Drops one side's choices and ticks only the given root; an empty root leaves the side without a choice.</summary>
    public void Replace(string side,string root) { mixed.Remove(side); Choices(side).Clear(); if (root.Length != 0) SetFolder(side,root,true); }
    /// <summary>Makes a folder the only root of its side and keeps the choices made below it; without a tick of its own only those stay, or the whole folder is ticked when their root is a deeper one.</summary>
    public void PickRoot(string side,string address) {
        var below=Choices(side).Where(p=>Relative(side,address,p.Key) is {Length:>0}).ToArray();
        Replace(side,below.Length==0 || Included(side,address) ? address : "");
        foreach(var (path,value) in below) Choices(side)[path]=value;
        if(Relative(side,address,Root(side)) is not "") Replace(side,address);
    }
    /// <summary>One side's choices by address: ticked or not, each differing from the folder above it.</summary>
    public IReadOnlyDictionary<string,bool> Picks(string side)=>Choices(side);
    internal Action UndoPoint() {
        var pc=local.ToArray(); var dropbox=remote.ToArray();
        return ()=>{
            local.Clear(); foreach(var (path,value) in pc) local.Add(path,value);
            remote.Clear(); foreach(var (path,value) in dropbox) remote.Add(path,value);
            mixed.Clear();
        };
    }
    /// <summary>Replaces both sides with a pair's roots and stored folder rules.</summary>
    public void Load(PairDef pair) => Load(pair,pair.Rules.Shown.Select(rule=>(rule.Path,FolderDraft.StoredState(rule))));
    /// <summary>Replaces both sides with a pair's roots and its folder states as a Save of the draft would leave them; <paramref name="ruled"/> are the paths with a stored rule.</summary>
    public void Load(PairDef pair,IEnumerable<string> ruled,FolderDraft draft) => Load(pair,ruled.Union(draft.Staged.Keys,PathNames.Comparer).Select(path=>(path,draft.Outcome(path))));
    private void Load(PairDef pair,IEnumerable<(string Path,string State)> folders) {
        Replace(OptionKeys.LocalValue,pair.LocalRoot); Replace(SetExclusion.Remote,pair.RemoteRoot);
        foreach(var (path,state) in folders.OrderBy(f=>f.Path.Length)) foreach(var side in new[]{OptionKeys.LocalValue,SetExclusion.Remote}) {
            var address=Child(side,side==OptionKeys.LocalValue?pair.LocalRoot:pair.RemoteRoot,path);
            var included=FolderDraft.SideIncluded(state,side);
            if(Included(side,Parent(side,address))!=included) Choices(side).TryAdd(address,included);
        }
    }
    /// <summary>Whether the choices differ from what the pair stores.</summary>
    public bool Differs(PairDef pair) {
        var original=new FolderSelection(); original.Load(pair);
        return !Same(local,original.local) || !Same(remote,original.remote);
        static bool Same(Dictionary<string,bool> a,Dictionary<string,bool> b) => a.Count==b.Count && a.All(k=>b.TryGetValue(k.Key,out var value) && value==k.Value);
    }
    /// <summary>Stages the shown choices as folder outcomes of a pair whose roots stay; a stored rule without a shown difference becomes Synced.</summary>
    public async Task StageUnchanged(PairDef pair,FolderDraft draft,Func<string,string,Task<FolderChild[]>> list) {
        var shown=await Drafted(list); draft.Clear();
        draft.Stage(pair.Rules.Shown.Select(r=>r.Path).Union(shown.Staged.Keys,PathNames.Comparer).Select(path=>(path,(string?)shown.Outcome(path))).ToArray());
    }
    /// <summary>Stages the shown choices at once, as <see cref="StageUnchanged"/> does. False, with nothing staged, when a root is only the folder around its ticks: what else is in it has to be listed first.</summary>
    public bool StageTicked(PairDef pair,FolderDraft draft) {
        if(!Included(OptionKeys.LocalValue,pair.LocalRoot) || !Included(SetExclusion.Remote,pair.RemoteRoot)) return false;
        draft.Stage(pair.Rules.Shown.Select(rule=>rule.Path).Concat(draft.Staged.Keys).Concat(Paths(pair.LocalRoot,pair.RemoteRoot)).Distinct(PathNames.Comparer)
            .Select(path=>(path,(string?)State(pair.LocalRoot,pair.RemoteRoot,path))).ToArray());
        return true;
    }
    // The paths, relative to these roots, with a choice of their own on either side; and the state that both sides' ticks give a path.
    private IEnumerable<string> Paths(string left,string right) => new[]{(Side:OptionKeys.LocalValue,Root:left),(Side:SetExclusion.Remote,Root:right)}
        .SelectMany(root=>Choices(root.Side).Keys.Select(address=>Relative(root.Side,root.Root,address)).OfType<string>());
    private string State(string left,string right,string path)=>FolderDraft.IncludedState(OptionKeys.LocalValue,Included(OptionKeys.LocalValue,Child(OptionKeys.LocalValue,left,path)),Included(SetExclusion.Remote,Child(SetExclusion.Remote,right,path)));
    private bool Included(string side,string? address) {
        var choices=Choices(side);
        for (; address != null; address=Parent(side,address)) if (choices.TryGetValue(address,out var value)) return value;
        return false;
    }
    /// <summary>Ticks or unticks a folder with everything below it.</summary>
    public void SetFolder(string side,string address,bool included) {
        if(side==OptionKeys.LocalValue) address=PathNames.NormalizeLocalPath(address);
        mixed.Remove(side); var choices=Choices(side);
        foreach(var path in choices.Keys.Where(p=>Relative(side,address,p)!=null).ToArray()) choices.Remove(path);
        if (Included(side,Parent(side,address)) != included) choices[address]=included;
    }
    /// <summary>Whether a folder is ticked, or null when choices below it differ.</summary>
    public bool? Tick(string side,string address) {
        if(!mixed.TryGetValue(side,out var parents)) {
            mixed[side]=parents=new(PathNames.Comparer);
            foreach(var path in Choices(side).Keys) for(var p=Parent(side,path);p!=null && parents.Add(p);p=Parent(side,p)) { }
        }
        return parents.Contains(address)?null:Included(side,address);
    }
    /// <summary>No projected outcome exists outside a chosen mapping or for a mixed subtree. With the listings read so far, an item that only one side holds
    /// has the state its Save gives it.</summary>
    public string? Outcome(string? relative,PairDef endpoints,FolderListings? listings=null) {
        if(relative==null || endpoints.LocalRoot.Length==0 || endpoints.RemoteRoot.Length==0)return null;
        var pc=Tick(OptionKeys.LocalValue,Child(OptionKeys.LocalValue,endpoints.LocalRoot,relative));
        var dbx=Tick(SetExclusion.Remote,Child(SetExclusion.Remote,endpoints.RemoteRoot,relative));
        if(pc==null || dbx==null) return null;
        var state=FolderDraft.IncludedState(OptionKeys.LocalValue,pc.Value,dbx.Value);
        return listings==null || relative.Length==0 ? state : FolderDraft.Held(state,relative,endpoints,listings,folder=>Outcome(folder,endpoints)!=null);
    }
    /// <summary>Whether a folder listed on both sides is Not synced under these choices; never the pair root.</summary>
    public bool Broken(string relative,PairDef endpoints,bool listedBoth) => listedBoth && relative.Length!=0 && Outcome(relative,endpoints)==FolderStateChange.NotSynced;
    /// <summary>The deepest folder that holds every ticked address of one side, "" without a tick; fails when they share none.</summary>
    public string Root(string side) {
        string? root=null;
        foreach(var (address,picked) in Choices(side)) if(picked) {
            root ??= address;
            while(Relative(side,root,address)==null) root=Parent(side,root) ?? throw new InvalidDataException(ClientText.Get(ClientKey.SeparateVolumes));
        }
        return root ?? "";
    }

    /// <summary>The rows of these choices for a new mapping; only the parents where the choices branch are listed.</summary>
    public async Task<FolderStateChange[]> Project(Func<string,string,Task<FolderChild[]>> list) =>
        [..(await Drafted(list)).InOrder.Select(row=>new FolderStateChange(row.Key,row.Value))];

    private async Task<FolderDraft> Drafted(Func<string,string,Task<FolderChild[]>> list) {
        var left=Root(OptionKeys.LocalValue); var right=Root(SetExclusion.Remote);
        if(left.Length==0 || right.Length==0) throw new InvalidDataException(nameof(Root));
        var branches=FolderDraft.Branches(Paths(left,right));
        var draft=new FolderDraft();
        draft.Stage(await FolderDraft.Spread("",branches,path=>State(left,right,path),left,right,list)); return draft;
    }
}
