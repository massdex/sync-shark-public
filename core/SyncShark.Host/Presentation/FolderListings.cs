using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>One editor snapshot: concurrent expansions and scope preview share the complete physical listing.</summary>
public sealed class FolderListings
{
    private readonly Dictionary<string,Task<FolderChild[]>> pending=new(PathNames.Comparer);
    private readonly Dictionary<string,HashSet<string>> folders=new(PathNames.Comparer);
    private static string Key(string side,string address)=>side+":"+address;
    /// <summary>Whether both definitions hold the same loaded rules and removals, so a listing made under one still fits the other.</summary>
    public static bool SameRules(PairDef? listed, PairDef? current) => current != null && ReferenceEquals(listed?.Rules.Exclusions, current.Rules.Exclusions) &&
        ReferenceEquals(listed?.Rules.Removals, current.Rules.Removals);
    /// <summary>One folder's listing, fetched once for all callers of this snapshot; a failed fetch is forgotten, so the next caller tries again.</summary>
    public async Task<FolderChild[]> Get(string side,string address,Func<Task<FolderChild[]>> fetch) {
        string key=Key(side,address);
        Task<FolderChild[]> read;
        lock(pending) {
            if(!pending.TryGetValue(key,out var found)) pending.Add(key,read=fetch());
            else read=found;
        }
        try { var rows=await read; lock(pending) if(!folders.ContainsKey(key)) folders[key]=rows.Where(c=>c.IsFolder).Select(c=>c.Name).ToHashSet(PathNames.Comparer); return rows; }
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
    public bool ContainsFolder(string side,string address,string name) { lock(pending) return folders.TryGetValue(Key(side,address),out var names) && names.Contains(name); }
}
