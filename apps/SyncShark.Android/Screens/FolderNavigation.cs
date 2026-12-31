using System;
using Android.Views;
using Android.Widget;
using AndroidX.Core.View;
using Google.Android.Material.Button;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Shared picker chrome; a crumb navigates without committing the selection.</summary>
internal static class FolderNavigation
{
    /// <summary>Starts the folder page of either side: its title, what the ticks do for sync, the signs, and Cancel and Save. <paramref name="syncs"/> is null for a folder that is not chosen for sync.</summary>
    internal static View Open(ScreenActivity ui,string title,bool? syncs,Action<bool> close)
    {
        ui.StartPage(title,false);
        ui.Actions((ClientText.Get(ClientKey.Cancel),()=>close(false),false,true),(ClientText.Get(ClientKey.Save),()=>close(true),true,true));
        var bar=ui.FindViewById<LinearLayout>(Resource.Id.page_buttons)!; bar.GetChildAt(0)!.Id=Resource.Id.folder_cancel; bar.GetChildAt(1)!.Id=Resource.Id.folder_save;
        var root=ui.LayoutInflater.Inflate(Resource.Layout.folder_task,ui.Page,false)!; ui.Page.AddView(root); Signs(root);
        var hint=root.FindViewById<TextView>(Resource.Id.folder_hint)!;
        if(syncs is {} pair) hint.Text=ClientText.Get(pair ? ClientKey.PickerUntick : ClientKey.PickerTick); else hint.Visibility=ViewStates.Gone;
        var message=root.FindViewById<TextView>(Resource.Id.folder_message)!;
        message.TextChanged+=(_,_)=>message.Visibility=string.IsNullOrEmpty(message.Text)?ViewStates.Gone:ViewStates.Visible;
        return root;
    }
    /// <summary>The signs beside a path; the layout names the search.</summary>
    internal static void Signs(View root)
    {
        root.FindViewById<ImageButton>(Resource.Id.folder_search)!.SetImageDrawable(ActivityIcon.Sign(root.Context!,GlyphPaths.Search));
        Sign(root,Resource.Id.folder_new,GlyphPaths.NewFolder,ClientKey.NewFolderAction);
    }
    internal static ImageButton Sign(View root,int id,string sign,ClientKey label)
    {
        var button=root.FindViewById<ImageButton>(id)!; button.SetImageDrawable(ActivityIcon.Sign(root.Context!,sign));
        button.ContentDescription=button.TooltipText=ClientText.Get(label); return button;
    }
    internal static void Back(global::Android.App.Activity ui,Func<bool> changed,Action discard)
    {
        if (!changed()) { discard(); return; }
        DetailSheet.Confirmation(ui).SetTitle(ClientText.Get(ClientKey.DiscardRules)).SetMessage(Resource.String.picker_discard)
            .SetPositiveButton(Resource.String.picker_confirm_discard,(_,_)=>discard())
            .SetNegativeButton(Resource.String.picker_keep_editing,(_,_)=>{}).Show();
    }
    /// <summary>The way back up. With <paramref name="here"/> the folder on screen ends it; a page that shows that folder as its first row leaves it out.</summary>
    internal static void Crumbs(View root,string label,string home,string relative,Func<string,string,string> child,Action<string> go,Action? above=null,bool here=true)
    {
        var bar=root.FindViewById<LinearLayout>(Resource.Id.folder_crumbs)!;bar.RemoveAllViews(); var ui=bar.Context!; var frame=(View)bar.Parent!;
        var parts=relative.Split('/',StringSplitOptions.RemoveEmptyEntries);var target=home;
        if(above!=null) {
            var all=ClientText.Get(ClientKey.AllAccounts);
            var top=new MaterialButton(ui,null,Resource.Attribute.shellPathPart){Icon=ActivityIcon.Dropbox(),IconPadding=0,ContentDescription=all,TooltipText=all};
            top.IconTint=top.TextColors; Place(top,above);
        }
        for(int i=0;i<(here?parts.Length+1:parts.Length);i++) {
            if(i>0)target=child(target,parts[i-1]);
            Add(i==0?label:parts[i-1],target,i==parts.Length);
        }
        if(!here && bar.ChildCount!=0) Arrow(); // It leads to the first row.
        frame.Visibility=bar.ChildCount==0?ViewStates.Invisible:ViewStates.Visible; // Without a path it still holds the signs at the end of the row.
        // The last part is where the user is; it is brought into view once the path has its width. A root alone shows its first word, which stands where its own words begin, not where the row does.
        bool alone=above==null && parts.Length==(here?0:1);
        OneShotPreDrawListener.Add(bar,new Java.Lang.Runnable(()=>frame.ScrollTo(alone==(alone ? (bar.GetChildAt(0) as TextView)?.Layout?.GetParagraphDirection(0)==global::Android.Text.TextLayoutDirection.RightToLeft : bar.LayoutDirection==LayoutDirection.Rtl) ? bar.Width : 0,0)));
        void Add(string text,string address,bool current) {
            if(bar.ChildCount!=0) Arrow();
            var part=new MaterialButton(ui,null,Resource.Attribute.shellPathPart){Text=text,Enabled=!current};
            if(current) part.SetTypeface(part.Typeface,global::Android.Graphics.TypefaceStyle.Bold);
            Place(part,()=>go(address));
        }
        void Arrow() {
            var sign=ActivityIcon.Sign(ui,GlyphPaths.Next,Resource.Dimension.crumb_arrow); sign.AutoMirrored=true;
            var arrow=new ImageView(ui){ImportantForAccessibility=ImportantForAccessibility.No}; arrow.SetImageDrawable(sign); bar.AddView(arrow);
        }
        void Place(MaterialButton button,Action tap){
            button.Click+=(_,_)=>tap();bar.AddView(button);
        }
    }
    internal static EditText Search(View root,string? query,Action changed)
    {
        var box=root.FindViewById(Resource.Id.folder_search_box)!;
        var input=root.FindViewById<EditText>(Resource.Id.folder_query)!;input.Text=query??"";
        box.Visibility=string.IsNullOrEmpty(input.Text)?ViewStates.Gone:ViewStates.Visible;
        input.TextChanged+=(_,_)=>changed();
        root.FindViewById(Resource.Id.folder_search)!.Click+=(_,_)=>{
            bool show=box.Visibility!=ViewStates.Visible;box.Visibility=show?ViewStates.Visible:ViewStates.Gone;
            if(show)input.RequestFocus();else input.Text="";
        };
        return input;
    }
    /// <summary>The search box of a Dropbox place. Its search key sends the text; typing sends nothing, and emptying the box sends "", which ends the search.</summary>
    internal static EditText DropboxSearch(ScreenActivity ui,View root,string? query,Action<string> search)
    {
        EditText input=null!; input=Search(root,query,()=>{ if(string.IsNullOrEmpty(input.Text)) search(""); });
        input.EditorAction+=(_,e)=>{
            e.Handled=true;
            if(e.Event?.Action==KeyEventActions.Up) return; // Android reports a hardware Enter when it goes down and again when it comes up.
            WindowCompat.GetInsetsController(ui.Window,input)!.Hide(WindowInsetsCompat.Type.Ime()); search(input.Text?.Trim() ?? "");
        };
        return input;
    }
}
