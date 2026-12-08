using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using PathNames=SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private SyncChoices restartChoices=new();
    private AddPairViewModel? creation;
    public AddPairViewModel? Creation { get=>creation; private set {
        if(!SetProperty(ref creation,value)) return;
        OnPropertyChanged(nameof(Creating)); OnPropertyChanged(nameof(EditorSave)); OnPropertyChanged(nameof(EditorDiscard));
        OnPropertyChanged(nameof(EditorChoices)); OnPropertyChanged(nameof(EditorBrowseLocal)); OnPropertyChanged(nameof(NameDraft)); OnPropertyChanged(nameof(EditorTitle));
    }}
    public bool Creating=>Creation!=null;
    public SyncChoices EditorChoices=>Creation?.Choices??restartChoices;
    public AsyncRelayCommand EditorSave=>Creation?.CreateCommand??Save;
    public AsyncRelayCommand EditorDiscard=>Creation?.CancelCommand??Discard;
    public AsyncRelayCommand EditorBrowseLocal=>Creation?.BrowseLocalCommand??BrowseLocal;
    internal DropboxFolderBrowser? Browser() {
        var pair=Selected?.Definition;
        var account=Creating ? Creation!.SelectedAccount : pair?.ConnectionId;
        return account==null ? null : new(this,host,pair,account);
    }
    internal void ChooseRemote(DropboxFolderBrowser browser,FolderNode node) {
        if(browser.Pair==null && Creation is {} add && add.SelectedAccount==browser.AccountId) add.DropboxPath="/"+node.RelativePath;
        else if(browser.Pair!=null && Selected?.Definition.Id==browser.Pair.Id) ShowRemoteFolder(node);
    }
    internal async Task<FolderChild[]> AccountChildren(string account,string path) {
        var children=new List<FolderChild>();
        var reply=await host.StreamAsync(HostMethods.For<FolderChildren>(),new FolderChildren(null,null,path,true,account),frame=>{
            var rows=frame.Deserialize<FolderChild[]>(ApiWire.Json)??throw new InvalidDataException();
            children.AddRange(rows.Where(c=>c.IsFolder && PathNames.IsSingleSegment(c.Name))); return Task.CompletedTask;
        },default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        return children.ToArray();
    }
}
