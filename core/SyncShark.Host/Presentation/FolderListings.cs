using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>One editor snapshot: concurrent expansions and scope preview share the complete physical listing.</summary>
public sealed class FolderListings
{
    private readonly Dictionary<string,Task<FolderChild[]>> pending=new(PathNames.Comparer);
    private readonly Dictionary<string,Dictionary<string,bool>> names=new(PathNames.Comparer); // Each listed name, and whether it is a folder.
    private static string Key(string side,string address)=>side+":"+address;
    /// <summary>Whether both definitions hold the same loaded rules and removals by value and order, so a listing made under one still fits the other.</summary>
    public static bool SameRules(PairDef? listed, PairDef? current) => current != null && listed != null &&
        (ReferenceEquals(listed.Rules.Exclusions, current.Rules.Exclusions) || listed.Rules.Exclusions.SequenceEqual(current.Rules.Exclusions)) &&
        (ReferenceEquals(listed.Rules.Removals, current.Rules.Removals) || listed.Rules.Removals.SequenceEqual(current.Rules.Removals));
    /// <summary>One folder's listing, fetched once for all callers of this snapshot; a failed fetch is forgotten, so the next caller tries again.</summary>
    public async Task<FolderChild[]> Get(string side,string address,Func<Task<FolderChild[]>> fetch) {
        string key=Key(side,address);
        Task<FolderChild[]> read;
        lock(pending) {
            if(!pending.TryGetValue(key,out var found)) pending.Add(key,read=fetch());
            else read=found;
        }
        try {
            var rows=await read;
            lock(pending) if(names.TryAdd(key,new(PathNames.Comparer))) foreach(var row in rows)
                names[key][row.Name]=row.IsFolder || names[key].GetValueOrDefault(row.Name);
            return rows;
        }
        catch { lock(pending) if(pending.GetValueOrDefault(key)==read) pending.Remove(key); throw; }
    }
    /// <summary>The names on either side of each folder above a synced row, for the folders this snapshot has listed on both sides; null when it has none.</summary>
    public IReadOnlyDictionary<string,string[]>? Siblings(PairDef pair,IEnumerable<FolderStateChange> rows) {
        Dictionary<string,string[]>? known=null;
        lock(pending) foreach(var parent in rows.Where(r=>r.State==FolderStateChange.Synced).SelectMany(r=>PathNames.Ancestors(r.Path)).Distinct(PathNames.Comparer)) {
            var local=FolderSelection.Child(OptionKeys.LocalValue,pair.LocalRoot,parent); var remote=FolderSelection.Child(SetExclusion.Remote,pair.RemoteRoot,parent);
            if(pending.GetValueOrDefault(Key(OptionKeys.LocalValue,local)) is not {IsCompletedSuccessfully:true} pc || pending.GetValueOrDefault(Key(SetExclusion.Remote,remote)) is not {IsCompletedSuccessfully:true} dbx) continue;
            (known??=new(PathNames.Comparer))[parent]=pc.Result.Concat(dbx.Result).Select(c=>c.Name).Distinct(PathNames.Comparer).ToArray();
        }
        return known;
    }
    /// <summary>Whether the listed folder at this address holds a folder of this name; false while it is not listed.</summary>
    public bool ContainsFolder(string side,string address,string name) { lock(pending) return names.TryGetValue(Key(side,address),out var listed) && listed.GetValueOrDefault(name); }
    /// <summary>Whether the listed folder at this address holds nothing of this name; false while it is not listed.</summary>
    internal bool Lacks(string side,string address,string name) { lock(pending) return names.TryGetValue(Key(side,address),out var listed) && !listed.ContainsKey(name); }
}
