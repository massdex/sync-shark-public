using Massdex.SyncShark.Desktop.Host.Contracts;
using SyncShark.Core.Contracts;
using static SyncShark.Cli.Shared.Api.FolderStateChange;
using static SyncShark.Cli.Shared.Api.FolderStateOutcome;

namespace Massdex.SyncShark.Desktop.Host.Fake;

public sealed partial class ReleasedCommandHost
{
    private static FolderStates Scope(PairRules rules,FolderStateChange[]? rows) {
        var outcomes=(rows??[]).Select(c=>new FolderStateOutcome(c.Path,Synced,Synced,false,c.State!,c.State==NotSynced?StopSync:None,null,null,NotKnown,FolderStateChange.Reachable(Synced,false),[])).ToArray();
        return new(outcomes,rules with { Exclusions=outcomes.Where(r=>r.State!=Synced).Select(r=>new Exclusion(r.Path,r.State==PcOnly?Kept.Local:r.State==DropboxOnly?Kept.Remote:Kept.Both)).ToArray(), Removals=[] });
    }
    private ApiResult FolderBatch(SetExclusion batch) {
        var info=pairs[batch.Id]; var rules=info.Definition.Rules;
        var next=rules.Exclusions.ToList(); var previews=new List<FolderStateOutcome>();
        var draft=new FolderDraft(); var (states,below,_)=FolderDraft.Index(rules.Exclusions); draft.Load(states,below);
        foreach(var change in batch.Rows) {
            var path=PathNames.NormalizeCommandPath(change.Path); var key=PathNames.Key(path);
            var stored=draft.CurrentState(path);
            var appeared=Items(batch.Id).Any(n=>n.Item.Path==path && n.Item.Appeared());
            var displayed=appeared?NotSynced:stored; var target=change.State??displayed;
            var reachable=FolderStateChange.Reachable(displayed, change.Notice!=null);
            if(!reachable.Contains(target)) return new(ApiResult.Invalid);
            var nested=target is PcOnly or DropboxOnly ? FolderStateChange.Descendants(rules.Exclusions, key) : Array.Empty<string>();
            var outcome=target==stored && !appeared ? None : target switch {PcOnly=>RemoveDropbox,DropboxOnly=>RemovePc,NotSynced=>StopSync,_ when displayed==PcOnly=>CopyToDropbox,_ when displayed==DropboxOnly=>CopyToPc,_=>SyncAgain};
            previews.Add(new(path,stored,displayed,appeared,target,outcome,null,null,NotKnown,reachable,nested));
            if(batch.Preview || change.State==null) continue;
            next.RemoveAll(r=>PathNames.Same(r.Path,path) || nested.Contains(r.Path,PathNames.Comparer));
            if(target!=Synced) next.Add(new(path,target==DropboxOnly?Kept.Remote:target==PcOnly?Kept.Local:Kept.Both));
        }
        var saved=batch.Preview?rules:rules with {Exclusions=next};
        if(!batch.Preview) {
            Put(info with {Definition=info.Definition with {Rules=saved}});
            Items(batch.Id).RemoveAll(n=>n.Item.Appeared() && batch.Rows.Any(r=>r.State!=null && PathNames.Same(r.Path,n.Item.Path)));
        }
        // A notice Save replies as the host does: Preview with its outcome rows, Confirm with a count per outcome word.
        if(batch.Rows.Any(r=>r.Notice!=null)) return new(ApiResult.Ok,batch.Preview ? new Page<FolderStateOutcome>(previews,null)
            : new NoticeActionResult(new Dictionary<string,long>{[NoticeActionResult.Done]=previews.Count},null));
        return new(ApiResult.Ok,new FolderStates(previews,saved));
    }
}
