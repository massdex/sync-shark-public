using SyncShark.Core.Store;
using FileVersion = (string Rev, string Hash, long Size);

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    /// <summary>The pair whose folder on the PC holds this pair's folder, the place of this folder in it, and what that pair last agreed on for the
    /// given keys, in their order. An online-only file that has to go up to a folder in the same account is then copied inside Dropbox.</summary>
    public (PairDef Outer,string Place,Func<string[],BaseFacts?[]> Agreed)? Covering { private get; init; }

    private bool CopiesInDropbox => Covering is {} c && c.Outer.SameAccountSpace(pair);

    // Each copy names its source by the proved file ID; the answer shows which version came. A file without that proof is not sent, and its content
    // is not fetched for it.
    private async Task CopyInDropbox(List<Step> steps,List<Recorded> results,bool ownedRoot,CancellationToken ct)
    {
        var (outer,place,agreed)=Covering!.Value;
        var paths=steps.ConvertAll(s=>On(s.Row,Side.Local)); var places=paths.ConvertAll(p=>PathNames.Child(place,p));
        var known=agreed([..places.Select(PathNames.Key)]);
        var ready=new List<(Step Step,string Path,MoveItem Copy,FileVersion Version)>();
        for(int i=0;i<steps.Count;i++)
        {
            ct.ThrowIfCancellationRequested();
            var s=steps[i]; var path=paths[i]; bool asking=false;
            async Task<RemoteFacts?> Ask(string address) { asking=true; var facts=(await reader.ReadOneAsync(address,ct)).Facts; asking=false; return facts; }
            try
            {
                if(writer is not IAccountFiles) throw new ItemFailedException(path,TextKey.FailLocalUnreadable,null);
                var version=Label(path,s.Row.Local);
                var from=PathNames.RootedDropboxPath(outer.RemoteRoot,places[i]); var to=Address(On(s.Row,Side.Remote));
                // Both pairs can have the same place in Dropbox. The file is then there before this pair has seen it.
                bool same=PathNames.Same(from,to);
                if(same && await Ask(to) is {} there)
                {
                    if(!Holds(there,version) || Label(path,s.Row.Local)!=version) throw new ChangedUnderneathException(path);
                    s=s with {Op=Op.Record};
                    results.Add(Report(s,Side.Remote,Settle(s,ownedRoot,path,s.Row.Local,there)));
                }
                else {
                    var id=await SourceId(path,known[i],version,Ask);
                    if(s.Row.Remote is {} old) {
                        if(old is not {IsFolder:false,Id.Length:>0,Rev.Length:>0} || old.Id==id || same) throw new ChangedUnderneathException(path);
                        to=PathNames.Folder(to)+Path.GetFileName(StageNames.For(pair));
                    }
                    ready.Add((s,path,new MoveItem(from,to,id),version));
                }
            }
            catch(Exception e) when(!ct.IsCancellationRequested && !RemoteReadStoppedException.IsAccountMoved(e))
            {
                // A lookup that breaks off or cannot be read is no answer about the file.
                results.Add(asking && e is not RefusedReadException {Reply.Outcome:Outcome.Permanent} ? Waiting(s,e) : Report(s,Side.Local,Error(s,e,Side.Local),e));
            }
        }
        // Left out, or changed on the PC, while the sources were looked up.
        ready.RemoveAll(r=>
        {
            try { return Excluded(r.Step) || Label(r.Path,r.Step.Row.Local)!=r.Version ? throw new ChangedUnderneathException(r.Path) : false; }
            catch(Exception e) when(!ct.IsCancellationRequested) { results.Add(Report(r.Step,Side.Local,Error(r.Step,e,Side.Local),e)); return true; }
        });
        if(ready.Count!=0) await Submit(ready.ConvertAll(r=>r.Step),ready.ConvertAll(_=>(PairActivitySlot.WorkingFile?)null),[],[],ready.ConvertAll(r=>r.Copy),[],
            results,ct,ownedRoot,null,ready.ConvertAll(r=>r.Version));
    }

    // Subsets retain their positions in the original reply. Only the move can publish a staged copy.
    private async Task<IReadOnlyList<WriteResult>> SendCopies(List<Step> sent,List<MoveItem> moves,List<FileVersion> versions,CancellationToken ct)
    {
        var account=(IAccountFiles)writer;
        var copies=await account.Relocate(moves,true,ct,_=>Task.FromResult(!sent.Exists(Excluded)));
        if(copies.Count!=sent.Count || sent.TrueForAll(s=>s.Row.Remote==null)) return copies;
        var answers=copies.ToArray(); var remove=new List<int>(); var publish=new List<int>(); var discard=new List<int>();
        var lost=new WriteResult(Outcome.Lost,null,null,null);
        string AddressOf(int i)=>Address(On(sent[i].Row,Side.Remote));
        for(int i=0;i<sent.Count;i++) {
            var s=sent[i];
            if(s.Row.Remote is not {} old || copies[i].Outcome!=Outcome.Done) continue;
            answers[i]=ct.IsCancellationRequested ? WriteResult.Cancelled : lost;
            if(ct.IsCancellationRequested || copies[i].Facts is not {IsFolder:false,Id.Length:>0,Rev.Length:>0} file || file.Id==old.Id || file.Id==moves[i].Id) continue;
            try {
                if(!Holds(file,versions[i])) answers[i]=copies[i]; // RecordReplies distinguishes a different hash from missing proof.
                else if(Excluded(s) || Label(On(s.Row,Side.Local),s.Row.Local)!=versions[i]) answers[i]=new(Outcome.Changed,null,null,null);
                else { remove.Add(i); continue; }
            } catch(Exception e) when(!RemoteReadStoppedException.IsAccountMoved(e)) { answers[i]=new(Outcome.Changed,null,null,null); log.Result(nameof(Op.Upload),nameof(Outcome.Changed),s.Row.Path,error:e); }
            discard.Add(i);
        }
        async Task Apply(List<int> rows,Func<Task<IReadOnlyList<WriteResult>>> send,Action<int,WriteResult> accept) {
            if(rows.Count==0 || ct.IsCancellationRequested) return;
            IReadOnlyList<WriteResult> replies;
            try { replies=await send(); }
            catch(Exception e) when(!RemoteReadStoppedException.IsAccountMoved(e)) { log.Result(nameof(SendCopies),nameof(Outcome.Lost),error:e); replies=[]; }
            for(int j=0;j<rows.Count;j++) accept(rows[j],replies.Count==rows.Count ? replies[j] : lost);
        }
        await Apply(remove,()=>writer.DeleteAsync(remove.ConvertAll(i=>new DeleteItem(AddressOf(i),sent[i].Row.Remote!.Rev)),ct),(i,r)=>{
            if(r.Outcome==Outcome.Done) {
                log.Line(LogLine.Effect(nameof(Op.DeleteRemote),On(sent[i].Row,Side.Remote),"",nameof(Side.Remote),sent[i].Row.Remote!.Size));
                answers[i]=WriteResult.Cancelled; publish.Add(i);
            } else { answers[i]=r; if(r.Outcome!=Outcome.Lost) discard.Add(i); }
        });
        await Apply(publish,()=>account.Relocate(publish.ConvertAll(i=>new MoveItem(moves[i].ToPath,AddressOf(i),copies[i].Facts!.Id)),false,ct),
            (i,r)=>answers[i]=r.Outcome==Outcome.Done && r.Facts?.Id!=copies[i].Facts!.Id ? lost : r);
        await Apply(discard,()=>writer.DeleteAsync(discard.ConvertAll(i=>new DeleteItem(moves[i].ToPath,copies[i].Facts!.Rev,copies[i].Facts!.Id)),ct),(i,r)=>{
            var path=PathNames.Folder(sent[i].Row.Path)+PathNames.Name(moves[i].ToPath);
            if(r.Outcome==Outcome.Done) log.Line(LogLine.Effect(nameof(Op.DeleteRemote),path,"",nameof(Side.Remote),copies[i].Facts!.Size));
            else log.Result(nameof(Op.DeleteRemote),r.Outcome.ToString(),path,r.Error ?? "");
        });
        return answers;
    }

    private async Task<string> SourceId(string path,BaseFacts? known,FileVersion version,Func<string,Task<RemoteFacts?>> ask)
    {
        if(known is {IsFolder:false,RemoteId:{Length:>0} id} && (known.RemoteRev,known.RemoteHash,known.RemoteSize)==version) return id;
        // The outer pair has no such record at this place, as after a move on the PC. Dropbox tells which file the version belongs to.
        return await ask(RemoteFacts.RevisionPrefix+version.Rev) is {Id.Length:>0} file && file.Rev==version.Rev && Holds(file,version)
            ? file.Id : throw new ItemFailedException(path,TextKey.FailLocalUnreadable,null);
    }
}
