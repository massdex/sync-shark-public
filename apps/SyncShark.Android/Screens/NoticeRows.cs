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

/// <summary>Recycles notice rows and keeps inspecting a file separate from acting on it.</summary>
internal sealed class NoticeRows(ScreenActivity ui,Notices notices,NoticeActions actions,IReadOnlyList<ItemInfo> items) : BaseAdapter<ItemInfo>
{
    public override int Count=>items.Count;
    public override ItemInfo this[int position]=>items[position];
    public override long GetItemId(int position)=>position;
    public override View GetView(int position,View convertView,ViewGroup parent)
    {
        var view=convertView ?? ui.LayoutInflater.Inflate(Resource.Layout.notice_row,parent,false);
        if(view.Tag is not Row row) view.Tag=row=new Row(ui,notices,actions,view);
        row.Show(items[position]); return view;
    }
    private sealed class Row : Java.Lang.Object
    {
        private readonly ScreenActivity ui;
        private readonly Notices notices;
        private readonly NoticeActions actions;
        private readonly TextView title,subtitle;
        private readonly View menu;
        private ItemInfo item;
        internal Row(ScreenActivity ui,Notices notices,NoticeActions actions,View view)
        {
            this.ui=ui;this.notices=notices;this.actions=actions;
            title=view.FindViewById<TextView>(Resource.Id.row_title);subtitle=view.FindViewById<TextView>(Resource.Id.row_detail);
            menu=view.FindViewById(Resource.Id.notice_row_actions);
            menu.Click+=(_,_)=>{if(!notices.working)actions.Menu(menu,item);};
            view.FindViewById(Resource.Id.notice_detail).Click+=(_,_)=>{if(!notices.working)Detail();};
        }
        internal void Show(ItemInfo value)
        {
            item=value; title.Text=Path.GetFileName(item.Path);
            subtitle.Text=string.Join(ui.GetString(Resource.String.row_separator),new[]{item.Text,notices.pair.Definition.Name}.Where(s=>!string.IsNullOrEmpty(s)));
            menu.Visibility=actions.Offered(item).Length==0?ViewStates.Gone:ViewStates.Visible;
            menu.ContentDescription=string.Format(ui.GetString(Resource.String.notice_actions_for),title.Text);
        }
        private void Detail() => new MaterialAlertDialogBuilder(ui).SetTitle(title.Text)
            .SetMessage(string.Join(Environment.NewLine,new[]{notices.pair.Definition.Name,item.Path,item.Text,item.Version}.Where(s=>!string.IsNullOrEmpty(s))))
            .SetPositiveButton(Resource.String.close,(_,_)=>{}).Show();
    }
}
