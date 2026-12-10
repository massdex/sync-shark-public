using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Dialog;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>One retained notice row with a separate overflow for the host-offered actions.</summary>
internal sealed class NoticeRows(ScreenActivity ui,Notices notices,NoticeActions actions,LinearLayout column)
{
    internal View Create(ItemInfo unused)
    {
        var view=ListRow.Create(column); var slot=ListRow.Trailing(view);
        var menu=ui.LayoutInflater.Inflate(Resource.Layout.row_overflow,slot,false);slot.AddView(menu);
        view.Tag=new Row(ui,notices,actions,view,menu);return view;
    }
    internal void Bind(View view,ItemInfo item)=>((Row)view.Tag).Show(item);
    private sealed class Row : Java.Lang.Object
    {
        private readonly ScreenActivity ui;
        private readonly Notices notices;
        private readonly NoticeActions actions;
        private readonly View view;
        private readonly View menu;
        private ItemInfo item;
        internal Row(ScreenActivity ui,Notices notices,NoticeActions actions,View view,View menu)
        {
            this.ui=ui;this.notices=notices;this.actions=actions;
            this.view=view;this.menu=menu;
            var title=view.FindViewById<TextView>(Resource.Id.row_title);title.SetSingleLine();title.Ellipsize=global::Android.Text.TextUtils.TruncateAt.End;
            menu.Click+=(_,_)=>{if(notices.RowsReady && !notices.working)actions.Menu(menu,item);};
            view.Click+=(_,_)=>{if(notices.RowsReady && !notices.working)Detail();};
        }
        internal void Show(ItemInfo value)
        {
            item=value; ListRow.Bind(view,Resource.Drawable.ic_notice,Path.GetFileName(item.Path),item.Text);
            menu.Visibility=actions.Offered(item).Length==0?ViewStates.Gone:ViewStates.Visible;
            menu.ContentDescription=string.Format(ui.GetString(Resource.String.notice_actions_for),Path.GetFileName(item.Path));
        }
        private void Detail() => new MaterialAlertDialogBuilder(ui).SetTitle(Path.GetFileName(item.Path))
            .SetMessage(string.Join(Environment.NewLine,new[]{notices.pair.Definition.Name,item.Path,item.Text,item.Version}.Where(s=>!string.IsNullOrEmpty(s))))
            .SetPositiveButton(Resource.String.close,(_,_)=>{}).Show();
    }
}
