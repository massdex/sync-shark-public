using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>A newly created folder and the rename bound to its observed identity.</summary>
public sealed record NewFolderEdit(string Name, Func<string, Task> Rename)
{
    /// <summary>Chooses an unused child name, creates it without replacement, and captures its identity for editing.</summary>
    public static async Task<NewFolderEdit> Create(bool local,string account,string directory,IEnumerable<string> children,
        Func<string,object,Func<JsonElement,Task>?,Task<ApiResult>> send,Func<ApiResult,string> failure)
    {
        var names=children.ToHashSet(PathNames.Comparer);
        var prefix=ClientText.Get(ClientKey.NewFolder); var name=prefix;
        for(int n=2;names.Contains(name);n++) name=ClientText.Format(ClientKey.NumberedFolderName,prefix,n);
        if(local) {
            var reply=await send(nameof(CreateFolder),new CreateLocalFolder(directory,name),null);
            if(!reply.IsOk() || ApiExchange.Optional<CreatedLocalFolder>(reply) is not {} made) throw new IOException(failure(reply));
            return new(name,async leaf=>{
                var renamed=await send(nameof(ItemMove),new RenameLocalFolder(directory,name,leaf,made),null);
                if(!renamed.IsOk()) throw new IOException(failure(renamed));
            });
        }
        var request=new CreateFolder(account,directory,name);
        var created=await send(nameof(CreateFolder),request,null);
        if(!created.IsOk())throw new IOException(failure(created));
        var item=await Stat(request.DropboxPath().TrimStart('/'));
        return new(name,async leaf=>{
            if(!PathNames.IsSingleSegment(leaf)) throw new ArgumentException(Core.Contracts.Text.Get(TextKey.UnsafePathSegment));
            var target=await Stat(directory.TrimStart('/'));
            var move=new ItemMove(account,[new(new(item.Path,item.Id,item.Rev),new(target.Path,target.Id),leaf)]);
            ItemOutcome? outcome=null;
            var reply=await send(nameof(ItemMove),move,json=>{outcome=json.Deserialize<ItemOutcome>(ApiExchange.Reply);return Task.CompletedTask;});
            if(!reply.IsOk() || outcome?.IsOk()!=true)throw new IOException(outcome?.Reason??reply.ShownReason()??ClientText.Get(ClientKey.ResultUnknown));
        });
        async Task<ItemMetadata> Stat(string path) {
            var reply=await send(nameof(ItemStat),new ItemStat(account,Path:path),null);
            return reply.IsOk() && ApiExchange.Optional<ItemMetadata>(reply) is {IsFolder:true} folder ? folder : throw new IOException(failure(reply));
        }
    }
}
