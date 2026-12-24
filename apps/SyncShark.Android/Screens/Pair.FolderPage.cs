using System.Collections.Generic;
using System.Linq;
using Android.OS;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private Bundle opening;
    private PhoneFolderPicker phone;
    private static readonly string[] FolderSides=[OptionKeys.LocalValue,SetExclusion.Remote];

    internal void BrowseSystemFolder(string path) => phone?.Browse(path);
    internal void ShowPhoneRefusal(string message) => phone?.ShowRefusal(message);
    private void BrowsePhone(string path,Bundle restored=null,string query="")
    {
        if (!FolderAccess.Allowed) { FolderAccess.OpenSettings(ui); return; }
        BeginFolderPage(restored);
        phone=new(ui,EndFolderPage,(address,child,refresh)=>FolderModel(OptionKeys.LocalValue,address,child,refresh),
            address=>BrowseChildren(OptionKeys.LocalValue,address),(parent,name)=>ui.Host.Request(ScreenHost.Method(nameof(CreateFolder)),new CreateLocalFolder(parent,name)),InvalidateFolders,FolderPageChanged) { Syncs=!Fresh && !Moving };
        phone.Show(path,query);
    }
    private void BeginFolderPage(Bundle restored)
    {
        if(ui is PairActivity) form.CloseHeader();
        opening=restored ?? new Bundle();
        if(restored==null) StoreFolderState(opening);
        ui.InvalidateOptionsMenu();
    }
    private void EndFolderPage(bool keep)
    {
        if(!keep) RestoreFolderState(opening);
        opening=null; phone=null; Render();
    }
    private void StoreFolderState(Bundle state)
    {
        state.PutString("local",draft.LocalRoot); state.PutString("remote",draft.RemoteRoot);
        state.PutBoolean("scopeChanged",projectUnchanged); StoreFolders(state);
        foreach(var side in FolderSides) {
            var picks=selection.Picks(side);
            state.PutStringArray(side+".picks",picks.Where(p=>p.Value).Select(p=>p.Key).ToArray());
            state.PutStringArray(side+".holes",picks.Where(p=>!p.Value).Select(p=>p.Key).ToArray());
        }
    }
    private void RestoreFolderState(Bundle state)
    {
        draft=draft with {LocalRoot=state?.GetString("local")??saved.LocalRoot,RemoteRoot=state?.GetString("remote")??saved.RemoteRoot};
        projectUnchanged=state?.GetBoolean("scopeChanged")==true;
        options.Clear(); RestoreFolders(state); RestoreSelection(state);
    }
    private bool FolderPageChanged()
    {
        foreach(var side in FolderSides) {
            if(Endpoint(draft,side)!=opening.GetString(side)) return true;
            var picks=selection.Picks(side); var yes=opening.GetStringArray(side+".picks"); var no=opening.GetStringArray(side+".holes");
            if(yes.Length+no.Length!=picks.Count || yes.Any(p=>!picks.TryGetValue(p,out var value)||!value) || no.Any(p=>!picks.TryGetValue(p,out var value)||value)) return true;
        }
        var paths=opening.GetStringArray("paths");
        return paths.Length!=folders.Staged.Count || paths.Any(path=>{
            var row=opening.GetBundle("folder:"+path);
            return !folders.Staged.TryGetValue(path,out var value) || value!=row.GetString("state") || Options(path)!=FolderOptions(row);
        }) || projectUnchanged!=opening.GetBoolean("scopeChanged");
    }
}
