using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>One editor snapshot: concurrent expansions and scope preview share the complete physical listing.</summary>
public sealed class FolderListings
{
    private readonly Dictionary<string,Task<FolderChild[]>> pending=new(PathNames.Comparer);
    private readonly Dictionary<string,HashSet<string>> folders=new(PathNames.Comparer);
    public static bool SameRules(PairDef? listed, PairDef? current) => current != null && ReferenceEquals(listed?.Rules.Exclusions, current.Rules.Exclusions);
    public async Task<FolderChild[]> Get(string side,string address,Func<Task<FolderChild[]>> fetch) {
        string key=PathNames.Child(side,address);
        Task<FolderChild[]> read;
        lock(pending) {
            if(!pending.TryGetValue(key,out var found)) pending.Add(key,read=fetch());
            else read=found;
        }
        try { var rows=await read; lock(pending) if(!folders.ContainsKey(key)) folders[key]=rows.Where(c=>c.IsFolder).Select(c=>c.Name).ToHashSet(PathNames.Comparer); return rows; }
        catch { lock(pending) if(pending.GetValueOrDefault(key)==read) pending.Remove(key); throw; }
    }
    public IReadOnlyDictionary<string,string[]>? Siblings(PairDef pair,IEnumerable<FolderStateChange> rows) {
        Dictionary<string,string[]>? known=null;
        lock(pending) foreach(var parent in rows.Where(r=>r.State==FolderDraft.UnexcludedState).SelectMany(r=>PathNames.Ancestors(r.Path)).Distinct(PathNames.Comparer)) {
            var local=FolderSelection.Child(OptionKeys.LocalValue,pair.LocalRoot,parent); var remote=FolderSelection.Child(SetExclusion.Remote,pair.RemoteRoot,parent);
            if(pending.GetValueOrDefault(PathNames.Child(OptionKeys.LocalValue,local)) is not {IsCompletedSuccessfully:true} pc || pending.GetValueOrDefault(PathNames.Child(SetExclusion.Remote,remote)) is not {IsCompletedSuccessfully:true} dbx) continue;
            (known??=new(PathNames.Comparer))[parent]=pc.Result.Concat(dbx.Result).Select(c=>c.Name).Distinct(PathNames.Comparer).ToArray();
        }
        return known;
    }
    public bool ContainsFolder(string side,string address,string name) { lock(pending) return folders.TryGetValue(PathNames.Child(side,address),out var names) && names.Contains(name); }
}
