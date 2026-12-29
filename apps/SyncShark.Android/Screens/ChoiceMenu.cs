using System;
using System.Threading.Tasks;
using Android.Content;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The menus of the app: actions with their signs on a sheet, or the current choice of a fixed set anchored to its trigger.</summary>
internal static class ChoiceMenu
{
    /// <summary>An empty menu of the platform for short entries, which have one line each.</summary>
    internal static PopupMenu Popup(View anchor)=>new(new ContextThemeWrapper(anchor.Context,Resource.Style.ThemeOverlay_SyncShark_Popup),anchor);

    /// <summary>An empty menu of actions below the name of their item. The name scrolls with the actions, so that a long one never takes their room.</summary>
    internal static BottomSheetDialog Sheet(Context ui,string name)
    {
        var menu=DetailSheet.Create(ui,name,out var body,out _);
        var head=(View)menu.FindViewById(Resource.Id.sheet_title)!.Parent!;
        ((ViewGroup)head.Parent!).RemoveView(head);
        body.AddView(head);
        return menu;
    }

    /// <summary>One action of a <see cref="Sheet"/>. All its words are shown, on as many lines as they need. Without a sign its place stays empty, so that all labels start at one line. A hint is a small line of its own below.</summary>
    internal static void Add(BottomSheetDialog menu,string label,string? sign,Action act,string? hint=null,bool enabled=true)
    {
        var row=SettingsCard.Row(menu.FindViewById<LinearLayout>(Resource.Id.sheet_body)!,label,hint,act:()=>{ menu.Dismiss(); act(); });
        // The words and the sign have one colour, and are grey together in an entry that is switched off.
        var colours=menu.Context.GetColorStateList(Resource.Color.m3_chip_assist_text_color)!;
        var words=row.FindViewById<TextView>(Resource.Id.row_title)!;
        words.SetTextColor(colours);
        var icon=row.FindViewById<ImageView>(Resource.Id.row_icon)!;
        icon.Visibility=sign==null ? ViewStates.Invisible : ViewStates.Visible;
        if(sign!=null) icon.SetImageDrawable(ActivityIcon.Sign(menu.Context,sign));
        icon.ImageTintList=colours;
        // The tint of the layout lies over the ink of the sign, so the ink shows through a translucent grey; here the colour takes its place.
        icon.ImageTintMode=global::Android.Graphics.PorterDuff.Mode.SrcIn;
        row.Enabled=words.Enabled=icon.Enabled=enabled;
    }

    /// <summary>An entry that copies a text.</summary>
    internal static void AddCopy(BottomSheetDialog menu,ScreenActivity ui,string label,string text)=>Add(menu,label,GlyphPaths.Copy,()=>ui.Run(()=>{
        var clipboard=(global::Android.Content.ClipboardManager)ui.GetSystemService(Context.ClipboardService)!;
        clipboard.PrimaryClip=ClipData.NewPlainText(label,text);
        LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Ok);
        return Task.CompletedTask;
    }));

    /// <summary>An entry that opens a page of the web outside the app.</summary>
    internal static void AddLink(BottomSheetDialog menu,ScreenActivity ui,ClientKey label,string link)=>Add(menu,ClientText.Get(label),GlyphPaths.External,()=>Open(ui,label.ToString(),link));

    /// <summary>Opens a page of the web outside the app, or says that the phone refused it. The log names the action <paramref name="logged"/>.</summary>
    internal static void Open(ScreenActivity ui,string logged,string link)
    {
        try { ui.StartActivity(new Intent(Intent.ActionView,global::Android.Net.Uri.Parse(link))); LogFiles.Result(logged,LogFiles.Requested); }
        catch(ActivityNotFoundException error) {
            LogFiles.Result(logged,ApiResult.Refused,detail:global::SyncShark.Host.RunLog.FailureTag(error));
            ui.Message(ui.GetString(Resource.String.request_not_completed));
        }
    }

    /// <summary>The choices of a fixed set at their trigger, with a mark at the current one. A <paramref name="sign"/> stands before every entry.</summary>
    internal static void Show<T>(View anchor,(T Value,string Label)[] options,T current,Action<T> choose,string? sign=null)
    {
        var menu=Popup(anchor);var entries=menu.Menu!;
        var icon=sign==null ? null : ActivityIcon.Sign(anchor.Context!,sign).GetConstantState();
        for(int i=0;i<options.Length;i++)entries.Add(0,i,i,options[i].Label)!.SetIcon(icon?.NewDrawable(anchor.Resources));
        menu.SetForceShowIcon(sign!=null);
        entries.SetGroupCheckable(0,true,true);
        int index=Array.FindIndex(options,o=>Equals(o.Value,current));if(index>=0)entries.GetItem(index)!.SetChecked(true);
        menu.MenuItemClick+=(_,e)=>{e.Handled=true;choose(options[e.Item!.ItemId].Value);};menu.Show();
    }
}
