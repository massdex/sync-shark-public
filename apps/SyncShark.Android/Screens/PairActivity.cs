using System;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Hosts one pair draft; Up and Back resolve the same pending edits.</summary>
[Activity]
public sealed class PairActivity : ScreenActivity
{
    private Pair editor;
    private Bundle pending;
    internal static void Open(Context context, string id = null, string appeared = null)
    {
        using var intent = new Intent(context, typeof(PairActivity));
        if (id != null) intent.PutExtra(nameof(PairId.Id), id);
        if (appeared != null) intent.PutExtra(nameof(FolderStateChange.Path), appeared);
        if (context is Main main) main.StartActivityForResult(intent, Main.EditRequest);
        else context.StartActivity(intent);
    }

    private const int SystemFolderRequest = 1; // Only activity-result request owned by this editor.
    internal bool OpenSystemPicker()
    {
        using var intent = new Intent(Intent.ActionOpenDocumentTree);
        try { StartActivityForResult(intent,SystemFolderRequest); return true; }
        catch (ActivityNotFoundException) { return false; }
    }
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent data)
    {
        base.OnActivityResult(requestCode,resultCode,data);
        if (requestCode != SystemFolderRequest || resultCode != Result.Ok) return;
        try {
            var path=Storage.FolderAccess.FromTree(data?.Data);
            if(pending?.GetString("phonePath")!=null) { pending.PutString("phonePath",path); pending.Remove("phoneQuery"); }
            else editor?.BrowseSystemFolder(path);
        } catch(Exception e) when(PhoneFolderPicker.StorageError(e)) {
            if(pending?.GetString("phonePath")!=null) pending.PutString("phoneRefusal",e.Message);
            else editor?.ShowPhoneRefusal(e.Message);
        }
    }

    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
        editor = new Pair(this); pending = state;
        Back.Enabled = true;
        StartPage(GetString(Resource.String.folder_settings));
        if (state?.GetBoolean("saving") == true) { Message(GetString(Resource.String.editor_interrupted)); return; }
        Run(async () => { await editor.Open(state, Intent.GetStringExtra(nameof(PairId.Id)), state == null ? Intent.GetStringExtra(nameof(FolderStateChange.Path)) : null); pending = null; });
    }

    internal override void PairsChanged() { base.PairsChanged(); editor?.ObserveRules(); }

    protected override void OnSaveInstanceState(Bundle state) { base.OnSaveInstanceState(state); if (pending != null) state.PutAll(pending); editor.Store(state); }
    internal override void LeaveTask() => editor.Leave();
    internal override bool SelectPeer(int id)
    {
        editor?.Leave(() => {
            using var result = new Intent(); result.PutExtra(Main.PeerResult,id);
            SetResult(Result.Ok,result); Finish();
        });
        return false;
    }
    internal void History(string pair,string path,bool folder) => editor.Leave(()=>{
        using var data=new Intent(); data.PutExtra(Main.PeerResult,Resource.Id.tab_activity); data.PutExtra(nameof(PairId.Id),pair);
        data.PutExtra(nameof(HistoryPath.Path),path); data.PutExtra(nameof(HistoryPath.Folder),folder); SetResult(Result.Ok,data); Finish();
    });
    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId == Resource.Id.save_pair) { editor?.SaveFromMenu(); return true; }
        if (item.ItemId == Resource.Id.discard_pair) { Finish(); return true; }
        if (item.ItemId == global::Android.Resource.Id.Home) { editor.Leave(); return true; }
        if (item.ItemId == 1) { editor.Remove(); return true; }
        return base.OnOptionsItemSelected(item);
    }
    public override bool OnCreateOptionsMenu(IMenu menu)
    {
        if (editor?.Editing != true) return base.OnCreateOptionsMenu(menu);
        var saveItem = menu.Add(0, Resource.Id.save_pair, 0, Resource.String.save);
        saveItem.SetShowAsAction(ShowAsAction.Always);
        saveItem.SetIcon(ActivityIcon.Draw(this, null, default, GlyphPaths.Save, Resource.Dimension.shell_icon_size));
        var discardItem = menu.Add(0, Resource.Id.discard_pair, 1, ClientText.Get("DiscardRules"));
        discardItem.SetShowAsAction(ShowAsAction.IfRoom);
        discardItem.SetIcon(ActivityIcon.Draw(this, null, default, GlyphPaths.Discard, Resource.Dimension.shell_icon_size));
        if (editor.CanRemove) menu.Add(0, 1, 2, ClientText.Get("Remove"));
        return base.OnCreateOptionsMenu(menu) || menu.Size() != 0;
    }
}
