using System;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;

namespace SyncShark.Android.Screens;

/// <summary>Shared picker chrome; a crumb navigates without committing the selection.</summary>
internal static class FolderNavigation
{
    internal static void Actions(View root,Action<bool> close)
    {
        root.FindViewById(Resource.Id.folder_save).Click+=(_,_)=>close(true);
        root.FindViewById(Resource.Id.folder_cancel).Click+=(_,_)=>close(false);
    }
    internal static void Back(global::Android.App.Activity ui,Func<bool> changed,Action discard)
    {
        if (!changed()) { discard(); return; }
        new Google.Android.Material.Dialog.MaterialAlertDialogBuilder(ui).SetMessage(Resource.String.picker_discard)
            .SetPositiveButton(SyncShark.Host.Presentation.ClientText.Get("DiscardRules"),(_,_)=>discard())
            .SetNegativeButton(Resource.String.cancel,(_,_)=>{}).Show();
    }
    internal static void Crumbs(View root,string label,string home,string relative,Func<string,string,string> child,Action<string> go)
    {
        var bar=root.FindViewById<LinearLayout>(Resource.Id.folder_crumbs);bar.RemoveAllViews();
        var parts=relative.Split('/',StringSplitOptions.RemoveEmptyEntries);var target=home;
        Add(label,home,parts.Length==0);
        for(int i=0;i<parts.Length;i++){target=child(target,parts[i]);Add(parts[i],target,i==parts.Length-1);}
        void Add(string text,string address,bool current){
            var button=new MaterialButton(bar.Context){Text=text,Enabled=!current};
            button.SetMinWidth(0); button.SetMinimumWidth(0);button.Click+=(_,_)=>go(address);bar.AddView(button);
        }
    }
    internal static EditText Search(View root,string query,Action changed)
    {
        var box=root.FindViewById(Resource.Id.folder_search_box);
        var input=root.FindViewById<EditText>(Resource.Id.folder_query);input.Text=query??"";
        box.Visibility=input.Text.Length>0?ViewStates.Visible:ViewStates.Gone;
        input.TextChanged+=(_,_)=>changed();
        root.FindViewById(Resource.Id.folder_search).Click+=(_,_)=>{
            bool show=box.Visibility!=ViewStates.Visible;box.Visibility=show?ViewStates.Visible:ViewStates.Gone;
            if(show)input.RequestFocus();else input.Text="";
        };
        return input;
    }
}
