using System.Collections.Immutable;

namespace Massdex.SyncShark.Engine.Local;

/// <summary>Projects one native page into a member's ordered changes; name halves, holds and failures go back to the reader.</summary>
internal sealed class JournalProjection
{
    // USN_REASON bits from winioctl.h; only the three data-change bits establish a content write.
    internal const uint Content=7, Create=0x100, Delete=0x200, Old=0x1000, New=0x2000, Links=0x10000, Reparse=0x100000, Close=0x80000000;
    internal readonly PairConfig pair;
    internal readonly JournalReader.Member m;
    internal readonly JournalPosition from;
    internal readonly string volume;
    internal readonly ImmutableDictionary<ulong,JournalReader.Half>.Builder old;
    internal readonly ImmutableDictionary<ulong,JournalReader.Hop> physical;
    internal readonly CancellationToken ct;
    internal readonly bool firstOnly;
    internal readonly List<JournalReader.Hop>? paired;
    internal readonly List<ulong>? starts;
    internal readonly Action<ulong,ulong>? defer;
    internal readonly PathScope scope;
    internal readonly IStore store;
    internal readonly ulong root;
    internal readonly List<Change> result=new();
    internal readonly Dictionary<ulong,(string? Path,IReadOnlyList<string>? Links)> locations=new();
    private readonly Dictionary<string,List<SyncedEntry>> saved=new();
    internal readonly Dictionary<ulong,string> movedParents=new();
    internal RemovalProof? victim;
    internal readonly List<RunEvent> uncertain=new();

    private JournalProjection(PairConfig pair,JournalReader.Member m,JournalPosition from,string volume,ImmutableDictionary<ulong,JournalReader.Half>.Builder old,
        ImmutableDictionary<ulong,JournalReader.Hop> physical,CancellationToken ct,bool firstOnly,List<JournalReader.Hop>? paired,List<ulong>? starts,Action<ulong,ulong>? defer)
    {
        (this.pair,this.m,this.from,this.volume,this.old,this.physical,this.ct)=(pair,m,from,volume,old,physical,ct);
        (this.firstOnly,this.paired,this.starts,this.defer)=(firstOnly,paired,starts,defer);
        scope=m.Scope!(); store=m.Store!; root=pair.Roots!.Local.FileId;
    }

    /// <summary>Project the records before end. A first-only probe stops at the first relevant change and keeps no half, hold or scope.</summary>
    internal static async Task<(List<Change> Changes,List<RunEvent> Records)> Project(PairConfig pair,JournalReader.Member m,JournalPosition from,string volume,IReadOnlyList<UsnRecord> records,ulong end,
        ImmutableDictionary<ulong,JournalReader.Half>.Builder old,ImmutableDictionary<ulong,JournalReader.Hop> physical,CancellationToken ct,bool firstOnly=false,List<JournalReader.Hop>? paired=null,List<ulong>? starts=null,Action<ulong,ulong>? defer=null)
    {
        var page=new JournalProjection(pair,m,from,volume,old,physical,ct,firstOnly,paired,starts,defer);
        page.victim=(await page.store.ArmedAsync(pair.PairId,ct).ConfigureAwait(false))?.Victim.Proof;
        foreach(var record in records)
        {
            ct.ThrowIfCancellationRequested(); if (record.Usn>=end || firstOnly && page.result.Count!=0) break;
            var flags=record.Reason;
            if ((flags & (Content|Create|Delete|Old|New|Links|Reparse|Close))==0) continue;
            if (record.FileId==page.root)
            {
                if ((flags&(Delete|Old|New|Reparse))!=0) throw new JournalRootChangedException(pair.LocalRoot);
                continue;
            }
            var id=LocalIdentity.FileIdText(record.FileId);
            var parent=LocalIdentity.FileIdText(record.ParentId);
            var rows=await page.BindingsAsync(id).ConfigureAwait(false);
            string? history=null;
            if (record.Name is {Length:>0} name && await page.FolderAsync(record.ParentId).ConfigureAwait(false) is { } folderPath)
                history=folderPath.Length==0 ? name : PathNames.Child(folderPath,name);
            await new JournalRecordProjection(page,record,id,parent,rows,history).ProjectAsync().ConfigureAwait(false);
        }
        return (page.result,page.uncertain);
    }

    /// <summary>Settle a record the page cannot classify by a scoped Repair of its own ends, owed before the
    /// page publishes. One end is its own binding, or else the nearest bound folder holding it; several ends take the nearest bound folder
    /// holding them all, so a move stays one move, or else each end alone. Only an end that is the root itself, or no known end, owes the
    /// root. One call per record: one run-log line and one owe.</summary>
    internal async Task ScopedAsync(ulong usn,string id,string? where,string branch,IEnumerable<string?> paths)
    {
        uncertain.Add(Record(usn,id,where,branch));
        var ends=paths.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        // A record with no known place is known only as "under the root": it owes the root, never nothing.
        if(ends.Count==0 || ends.Contains(string.Empty)) { await store.OweScopeAsync(pair.PairId,new(string.Empty,string.Empty),ct).ConfigureAwait(false); return; }
        foreach(var place in PathNames.Ancestors(ends[0]).Prepend(ends[0]))
            if(ends.All(end=>PathNames.IsSelfOrUnder(end,place)) && await Saved(place).ConfigureAwait(false) is { } at && (at.IsFolder || ends.Count==1))
            { await store.OweScopeAsync(pair.PairId,new(at.LocalPath,at.DropboxPath),ct).ConfigureAwait(false); return; }
        foreach(var end in ends)
            await store.OweScopeAsync(pair.PairId,await Saved(end).ConfigureAwait(false) is { } at ? new(at.LocalPath,at.DropboxPath) :
                new(end,await PathNames.CounterpartAsync(pair.PairId,Side.Local,end,store,ct).ConfigureAwait(false)),ct).ConfigureAwait(false);
        Task<SyncedEntry?> Saved(string path) => store.FindAsync(pair.PairId,Side.Local,PathNames.KeyFor(Side.Local,path),ct);
    }

    /// <summary>A folder's path in the pair as this page knows it: the root (empty), a folder moved on this page, or its one binding.</summary>
    internal async Task<string?> FolderAsync(ulong id)
    {
        if (id==root) return string.Empty;
        if (movedParents.TryGetValue(id,out var moved)) return moved;
        if (physical.TryGetValue(id,out var hop)) return hop.FolderPath!;
        return await BindingsAsync(LocalIdentity.FileIdText(id)).ConfigureAwait(false) is [var binding] ? binding.LocalPath : null;
    }
    /// <summary>Every place a folder is known by: its page path when the id is given and known (FolderAsync), the root, or each of
    /// its saved names, so a folder with several names gives all of them as ends, never none.</summary>
    internal async Task<IEnumerable<string?>> PlacesAsync(string folderId) => folderId==LocalIdentity.FileIdText(root) ? [string.Empty] :
        (await BindingsAsync(folderId).ConfigureAwait(false)).Select(row=>(string?)row.LocalPath);
    internal async Task<IEnumerable<string?>> PlacesAsync(ulong id,string folderId) =>
        await FolderAsync(id).ConfigureAwait(false) is { } at ? [at] : await PlacesAsync(folderId).ConfigureAwait(false);
    internal static RunEvent Record(ulong usn,string id,string? where,string branch) =>
        new(RunEventKind.Wait,nameof(JournalReader),where ?? string.Empty,Text.Get(TextKey.JournalUncertainRecord,
            (TextArg.Value,usn.ToString(System.Globalization.CultureInfo.InvariantCulture)),(TextArg.Id,id),(TextArg.Reason,branch)),string.Empty){Side=Side.Local};

    internal static bool MetadataFailure(Exception e) => e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ChangedUnderneathException or ItemFailedException;
    internal static bool BoundRootChanged(Exception error,PairConfig pair) => error is ChangedUnderneathException changed && PathNames.Same(changed.Path,pair.LocalRoot);

    internal bool Excluded(string path,bool folder) => scope.Excludes(path,null,folder) &&
        !(scope.Exclusions.Any(e=>!e.Keep && e.Side==Side.Local && PathNames.IsSelfOrUnder(path,e.Path)) && !scope.Configured.Excludes(path,null,folder));

    internal async Task<List<SyncedEntry>> BindingsAsync(string id)
    {
        if (saved.TryGetValue(id,out var bindings)) return bindings;
        bindings=[]; await foreach(var row in store.ByIdAsync(pair.PairId,Side.Local,id,ct)) bindings.Add(row);
        return saved[id]=bindings;
    }
}
