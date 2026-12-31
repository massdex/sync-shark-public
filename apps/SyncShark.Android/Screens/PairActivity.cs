using System;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Hosts one pair draft; Up and Back resolve the same pending edits.</summary>
[Activity]
public sealed class PairActivity : ScreenActivity
{
    private Pair? editor;
    private Bundle? pending;
    internal static void Open(Context context, string? id = null, string? appeared = null, string? template = null)
    {
        using var intent = new Intent(context, typeof(PairActivity));
        if (id != null) intent.PutExtra(nameof(PairId.Id), id);
        if (appeared != null) intent.PutExtra(nameof(FolderStateChange.Path), appeared);
        if (template != null) intent.PutExtra(nameof(PairDraft), template);
        if (context is Main main) main.StartActivityForResult(intent, Main.EditRequest);
        else context.StartActivity(intent);
    }

    private const int SystemFolderRequest = 1; // Only activity-result request owned by this editor.
    internal bool OpenSystemPicker()
    {
        using var intent = new Intent(Intent.ActionOpenDocumentTree);
        try { StartActivityForResult(intent,SystemFolderRequest); return true; }
        catch (ActivityNotFoundException error) { LogFiles.Result(nameof(ClientKey.ChooseFolderTitle),ApiResult.Refused,detail:global::SyncShark.Host.RunLog.FailureTag(error)); return false; }
    }
    /// <summary>Gives the editor the folder chosen in Android's own picker, or the reason why it cannot be used.</summary>
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode,resultCode,data);
        if (requestCode != SystemFolderRequest) return;
        if (resultCode != Result.Ok) { LogFiles.Result(nameof(ClientKey.ChooseFolderTitle),global::SyncShark.Core.Contracts.LogLine.Stopped); return; }
        try {
            var path=Storage.FolderAccess.FromTree(data?.Data);
            LogFiles.Result(nameof(ClientKey.ChooseFolderTitle),ApiResult.Ok);
            if(pending?.GetString("phonePath")!=null) { pending.PutString("phonePath",path); pending.Remove("phoneQuery"); }
            else editor?.BrowseSystemFolder(path);
        } catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            var said=LogFiles.Report(nameof(Storage.FolderAccess.FromTree),e);
            if(pending?.GetString("phonePath")!=null) pending.PutString("phoneRefusal",said);
            else editor?.ShowPhoneRefusal(said);
        }
    }

    /// <summary>Opens the editor for the pair in the intent, or for a new one, with the edits that Android kept when it last closed this screen.</summary>
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        editor = new Pair(this); pending = state;
        Back.Enabled = true;
        StartPage(GetString(Resource.String.folder_settings));
        Run(async () => { await editor.Open(state, Intent!.GetStringExtra(nameof(PairId.Id)), state == null ? Intent.GetStringExtra(nameof(FolderStateChange.Path)) : null, Intent.GetStringExtra(nameof(PairDraft))); pending = null; });
    }

    /// <summary>Returning from Settings changes only the inherited list.</summary>
    protected override void OnResume() { base.OnResume(); editor?.RefreshInherited(); }
    internal override void PairsChanged() { base.PairsChanged(); editor?.ObserveRules(); }

    protected override void OnSaveInstanceState(Bundle state) { base.OnSaveInstanceState(state); if (pending != null) state.PutAll(pending); editor?.Store(state); }
    internal override void LeaveTask() => editor?.Leave();
    internal override bool SelectPeer(int id)
    {
        editor?.Leave(() => {
            using var result = new Intent(); result.PutExtra(Main.PeerResult,id);
            SetResult(Result.Ok,result); Finish();
        });
        return false;
    }
    internal void History(string pair,string path,bool folder) => editor?.Leave(()=>{
        using var data=new Intent(); data.PutExtra(Main.PeerResult,Resource.Id.tab_activity); data.PutExtra(nameof(PairId.Id),pair);
        data.PutExtra(nameof(HistoryPath.Path),path); data.PutExtra(nameof(HistoryPath.Folder),folder); SetResult(Result.Ok,data); Finish();
    });
    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId == global::Android.Resource.Id.Home) { editor?.Leave(); return true; }
        if (item.ItemId == 1) { editor?.Remove(); return true; }
        return base.OnOptionsItemSelected(item);
    }
    /// <summary>Offers to remove the pair, below its name, where the editor allows it.</summary>
    public override bool OnCreateOptionsMenu(IMenu? menu)
    {
        if (editor?.Editing != true) return base.OnCreateOptionsMenu(menu);
        if (editor.CanRemove) {
            menu!.Add(0, 0, 1, editor.Name)!.SetEnabled(false); // The menu says which pair it is for.
            menu!.Add(0, 1, 2, ClientText.Get(ClientKey.RemovePairMenu));
        }
        return base.OnCreateOptionsMenu(menu) || menu!.Size() != 0;
    }
}
