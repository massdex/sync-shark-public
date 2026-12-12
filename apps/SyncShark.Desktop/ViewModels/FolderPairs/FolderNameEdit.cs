using Massdex.SyncShark.Desktop.Presentation;
namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>One newly created folder's rename draft. Cancelling leaves that folder on disk.</summary>
public sealed class FolderNameEdit : ViewModelBase
{
    internal FolderNameEdit(FolderNode child,Func<string,Task> rename) {
        Name=child.Name; Cancel=Command(()=>{child.Edit=null;});
        Commit=Command(async ()=>{ if(Name!=child.Name) await rename(Name); child.Edit=null; },()=>child.Edit==this);
    }
    /// <summary>The proposed sibling name.</summary>
    public string Name { get; set; }
    /// <summary>Applies the rename before closing.</summary>
    public AsyncRelayCommand Commit {get;}
    /// <summary>Closes without a write.</summary>
    public AsyncRelayCommand Cancel {get;}
}
