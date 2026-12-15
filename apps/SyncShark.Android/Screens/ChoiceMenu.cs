using System;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>A themed menu anchored to its trigger that marks the current choice of a fixed set.</summary>
internal static class ChoiceMenu
{
    internal static PopupMenu Popup(View anchor) => new(new ContextThemeWrapper(anchor.Context,Resource.Style.ThemeOverlay_SyncShark_Popup),anchor);

    internal static void Show<T>(View anchor,(T Value,string Label)[] options,T current,Action<T> choose)
    {
        var menu=Popup(anchor);
        for(int i=0;i<options.Length;i++)menu.Menu.Add(0,i,i,options[i].Label);
        menu.Menu.SetGroupCheckable(0,true,true);
        int index=Array.FindIndex(options,o=>Equals(o.Value,current));if(index>=0)menu.Menu.GetItem(index).SetChecked(true);
        menu.MenuItemClick+=(_,e)=>{e.Handled=true;choose(options[e.Item.ItemId].Value);};menu.Show();
    }
}
