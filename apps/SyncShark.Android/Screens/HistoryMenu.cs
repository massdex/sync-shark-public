using System;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>The history action for a selected pair, folder or file.</summary>
internal static class HistoryMenu
{
    internal static void Show(View anchor,Action select)
    {
        var menu=new PopupMenu(anchor.Context,anchor); menu.Menu.Add(Resource.String.show_history);
        menu.MenuItemClick+=(_,e)=>{e.Handled=true; select();}; menu.Show();
    }
}
