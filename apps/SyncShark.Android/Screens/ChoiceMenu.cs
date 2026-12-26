using System;
using System.Threading.Tasks;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>A themed menu anchored to its trigger: actions with their signs, or the current choice of a fixed set.</summary>
internal static class ChoiceMenu
{
    /// <summary>An empty menu; a title stands on top as an entry that cannot be chosen.</summary>
    internal static PopupMenu Popup(View anchor,string? title=null)
    {
        var menu=new ThemedMenu(new ContextThemeWrapper(anchor.Context,Resource.Style.ThemeOverlay_SyncShark_Popup),anchor);
        if(title!=null)Note(menu,title);
        return menu;
    }

    /// <summary>One entry of a menu from <see cref="Popup"/>. Without a sign its place stays empty, so that all labels start at one line. A hint is a small line of its own below.</summary>
    internal static void Add(PopupMenu menu,string label,string? sign,Action act,string? hint=null,bool enabled=true)
    {
        var entries=menu.Menu!;
        var item=entries.Add(0,entries.Size(),0,label)!;
        item.SetIcon(sign==null?Blank(menu):ActivityIcon.Sign(((ThemedMenu)menu).Ui,sign));
        item.SetEnabled(enabled);
        item.SetOnMenuItemClickListener(new MenuAction(act));
        menu.SetForceShowIcon(true);
        if(hint!=null)Note(menu,hint).SetIcon(Blank(menu));
    }

    /// <summary>An entry that copies a text.</summary>
    internal static void AddCopy(PopupMenu menu,ScreenActivity ui,string label,string text)=>Add(menu,label,GlyphPaths.Copy,()=>ui.Run(()=>{
        var clipboard=(global::Android.Content.ClipboardManager)ui.GetSystemService(Context.ClipboardService)!;
        clipboard.PrimaryClip=ClipData.NewPlainText(label,text);
        LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Ok);
        return Task.CompletedTask;
    }));

    /// <summary>An entry that opens a page of the web outside the app.</summary>
    internal static void AddLink(PopupMenu menu,ScreenActivity ui,ClientKey label,string link)=>Add(menu,ClientText.Get(label),GlyphPaths.External,()=>Open(ui,label.ToString(),link));

    /// <summary>Opens a page of the web outside the app, or says that the phone refused it. The log names the action <paramref name="logged"/>.</summary>
    internal static void Open(ScreenActivity ui,string logged,string link)
    {
        try { ui.StartActivity(new Intent(Intent.ActionView,global::Android.Net.Uri.Parse(link))); LogFiles.Result(logged,LogFiles.Requested); }
        catch(ActivityNotFoundException error) {
            LogFiles.Result(logged,ApiResult.Refused,detail:global::SyncShark.Host.RunLog.FailureTag(error));
            ui.Message(ui.GetString(Resource.String.request_not_completed));
        }
    }

    // The platform's entry holds one line, so a name or a hint is an entry without an action.
    private static IMenuItem Note(PopupMenu menu,string text)
    {
        var small=new SpannableString(text);
        small.SetSpan(new TextAppearanceSpan(((ThemedMenu)menu).Ui,Resource.Style.RowText),0,text.Length,SpanTypes.ExclusiveExclusive);
        var item=menu.Menu!.Add(small)!;
        item.SetEnabled(false);
        return item;
    }

    private static Drawable Blank(PopupMenu menu)
    {
        int size=((ThemedMenu)menu).Ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_icon_size);
        var blank=new GradientDrawable();blank.SetSize(size,size);
        return blank;
    }

    internal static void Show<T>(View anchor,(T Value,string Label)[] options,T current,Action<T> choose)
    {
        var menu=Popup(anchor);var entries=menu.Menu!;
        for(int i=0;i<options.Length;i++)entries.Add(0,i,i,options[i].Label);
        entries.SetGroupCheckable(0,true,true);
        int index=Array.FindIndex(options,o=>Equals(o.Value,current));if(index>=0)entries.GetItem(index)!.SetChecked(true);
        menu.MenuItemClick+=(_,e)=>{e.Handled=true;choose(options[e.Item!.ItemId].Value);};menu.Show();
    }

    // The platform's menu does not give back its context, and the signs take their colour from its theme.
    private sealed class ThemedMenu(Context ui,View anchor):PopupMenu(ui,anchor) { internal readonly Context Ui=ui; }

    private sealed class MenuAction(Action act):Java.Lang.Object,IMenuItemOnMenuItemClickListener
    { public bool OnMenuItemClick(IMenuItem item) { act(); return true; } }
}
