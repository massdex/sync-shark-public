using System;
using Android.Views;

namespace SyncShark.Android.Screens;

/// <summary>The history action for a selected pair, folder or file.</summary>
internal static class HistoryMenu
{
    internal static void Show(View anchor,Action select)
    {
        var menu=ChoiceMenu.Popup(anchor); menu.Menu!.Add(Resource.String.show_history);
        menu.MenuItemClick+=(_,e)=>{e.Handled=true; select();}; menu.Show();
    }
}
