using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;
namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel
{
    /// <summary>Describes a historical version and its download and restore commands.</summary>
    public sealed record VersionRow(string Label,AsyncRelayCommand Download,AsyncRelayCommand Restore);
    /// <summary>Version rows for the selected file.</summary>
    public VersionRow[] Versions {get;private set;}=[];
    /// <summary>Whether further revisions are available from the provider.</summary>
    public bool MoreVersions {get;private set;}
    /// <summary>Read-only PDF data for the selected preview.</summary>
    public ReadOnlyMemory<byte>? Pdf {get;private set;}
    /// <summary>Playback URI for the selected video.</summary>
    public Uri? Video {get;private set;}
    private string? previewError;
    /// <summary>A failure retried by reopening the current preview rather than reloading the folder.</summary>
    public string? PreviewError {get=>previewError;internal set=>SetProperty(ref previewError,value);}
    private CancellationTokenSource? media;
    private void ClearMedia(){media?.Cancel();media=null;PreviewError=null;Pdf=null;Video=null;Versions=[];MoreVersions=false;MediaChanged();}
    private void MediaChanged(){foreach(var key in new[]{nameof(Pdf),nameof(Video),nameof(Versions),nameof(MoreVersions)})OnPropertyChanged(key);}
    private async Task History(){ClearMedia();var row=Selected.Single();var account=Current.Account;using var stop=new CancellationTokenSource();media=stop;
        try{var reply=await host.Call(HostMethods.For<ItemRevisions>(),new ItemRevisions(account,row.Path),stop.Token);
            if(stop.IsCancellationRequested)return;
            if(HostOutcomeText.Data<RevisionList>(reply) is not {} versions){ErrorMessage=HostOutcomeText.Display(reply);return;}
            Versions=versions.Items.Select(v=>new VersionRow(ClientText.Format(ClientKey.FilesVersion,DateTimeOffset.FromUnixTimeSeconds(v.Modified).LocalDateTime,ClientText.FormatSize((ulong)v.Size),v.Rev),Command(()=>Download(v.Rev)),Command(()=>Restore(v.Rev)))).ToArray();MoreVersions=versions.More;MediaChanged();
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){}finally{if(media==stop)media=null;}}
    private async Task LoadPreview(){ClearMedia();using var stop=new CancellationTokenSource();media=stop;using var bytes=new MemoryStream();
        try{var reply=await host.StreamAsync(HostMethods.For<ItemPreview>(),new ItemPreview(Current.Account,Selected.Single().Path),frame=>{
            if(!stop.IsCancellationRequested)bytes.Write((frame.Deserialize<PreviewChunk>(ApiExchange.Reply)??throw new InvalidDataException()).Bytes);return Task.CompletedTask;},stop.Token);
            if(stop.IsCancellationRequested)return;
            if(!reply.IsOk() || HostOutcomeText.Data<PreviewResult>(reply) is not {} result){PreviewError=HostOutcomeText.Display(reply);return;}
            if(result.Kind=="pdf"){Pdf=new ReadOnlyMemory<byte>(bytes.GetBuffer(),0,(int)bytes.Length);}else if(result.Kind=="video" && Uri.TryCreate(result.Url,UriKind.Absolute,out var url) && url.Scheme==Uri.UriSchemeHttps)Video=url;else throw new InvalidDataException();MediaChanged();
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){}catch(Exception ex) when(ex is not OutOfMemoryException){if(!stop.IsCancellationRequested)PreviewError=ex.Message;}finally{if(media==stop)media=null;}}
}
