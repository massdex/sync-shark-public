using System;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>A themed menu anchored to its trigger: actions with their signs, or the current choice of a fixed set.</summary>
internal static class ChoiceMenu
{
    /// <summary>An empty menu; a title stands on top as an entry that cannot be chosen.</summary>
    internal static PopupMenu Popup(View anchor,string title=null)
    {
        var menu=new ThemedMenu(new ContextThemeWrapper(anchor.Context,Resource.Style.ThemeOverlay_SyncShark_Popup),anchor);
        if(title!=null)Note(menu,title);
        return menu;
    }

    /// <summary>One entry of a menu from <see cref="Popup"/>. Without a sign its place stays empty, so that all labels start at one line. A hint is a small line of its own below.</summary>
    internal static void Add(PopupMenu menu,string label,string sign,Action act,string hint=null,bool enabled=true)
    {
        var item=menu.Menu.Add(0,menu.Menu.Size(),0,label);
        item.SetIcon(sign==null?Blank(menu):ActivityIcon.Sign(((ThemedMenu)menu).Ui,sign)).SetEnabled(enabled).SetOnMenuItemClickListener(new MenuAction(act));
        menu.SetForceShowIcon(true);
        if(hint!=null)Note(menu,hint).SetIcon(Blank(menu));
    }

    // The platform's entry holds one line, so a name or a hint is an entry without an action.
    private static IMenuItem Note(PopupMenu menu,string text)
    {
        var small=new SpannableString(text);
        small.SetSpan(new TextAppearanceSpan(((ThemedMenu)menu).Ui,Resource.Style.RowText),0,text.Length,SpanTypes.ExclusiveExclusive);
        return menu.Menu.Add(small).SetEnabled(false);
    }

    private static Drawable Blank(PopupMenu menu)
    {
        int size=((ThemedMenu)menu).Ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_icon_size);
        var blank=new GradientDrawable();blank.SetSize(size,size);
        return blank;
    }

    internal static void Show<T>(View anchor,(T Value,string Label)[] options,T current,Action<T> choose)
    {
        var menu=Popup(anchor);
        for(int i=0;i<options.Length;i++)menu.Menu.Add(0,i,i,options[i].Label);
        menu.Menu.SetGroupCheckable(0,true,true);
        int index=Array.FindIndex(options,o=>Equals(o.Value,current));if(index>=0)menu.Menu.GetItem(index).SetChecked(true);
        menu.MenuItemClick+=(_,e)=>{e.Handled=true;choose(options[e.Item.ItemId].Value);};menu.Show();
    }

    // The platform's menu does not give back its context, and the signs take their colour from its theme.
    private sealed class ThemedMenu(Context ui,View anchor):PopupMenu(ui,anchor) { internal readonly Context Ui=ui; }

    private sealed class MenuAction(Action act):Java.Lang.Object,IMenuItemOnMenuItemClickListener
    { public bool OnMenuItemClick(IMenuItem item) { act(); return true; } }
}
