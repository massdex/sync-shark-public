using System;
using System.IO;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Shows notices through Activity's table, always binding the owning pair with the action target.</summary>
internal sealed class NoticeRows(ScreenActivity ui,Notices notices,NoticeActions actions)
    : ActivityTable<NoticeRows.Target,(string,string,string)>(ui,target=>{
        if(!notices.RowsReady || notices.working)return;
        var item=target.Item;
        DetailSheet.Confirmation(ui).SetTitle(target.Title)
            .SetMessage(string.Join(Environment.NewLine,new[]{item.Code==nameof(global::SyncShark.Core.Contracts.TextKey.MutedItem)?null:target.Pair.Definition.Name,item.Path,item.Text,item.Detail,item.Version}.Where(s=>!string.IsNullOrEmpty(s))))
            .SetPositiveButton(Resource.String.close,(_,_)=>{}).Show();
    })
{
    internal sealed record Target(PairInfo Pair,ItemInfo Item)
    {
        internal string Title=>Path.GetFileName(Item.Path) is {Length:>0} name?name:ClientText.Get(ClientKey.Notices);
    }
    protected override (string,string,string) Key(Target target)=>(target.Pair.Definition.Id,target.Item.Path,target.Item.Code);
    protected override void Bind(View row,Target target)
    {
        var item=target.Item;
        var ui=row.Context;
        var title=target.Title;
        var detail=string.IsNullOrEmpty(item.Path) || item.Path==title ? item.Text :
            string.Join(ui.GetString(Resource.String.row_separator),item.Text,item.Path);
        ListRow.Bind(row,Resource.Drawable.ic_notice,title,detail);
        row.FindViewById<TextView>(Resource.Id.activity_pair).Text=target.Pair.Definition.Name;
        row.ContentDescription=target.Pair.Definition.Name+ui.GetString(Resource.String.row_separator)+row.ContentDescription;
        row.FindViewById(Resource.Id.row_completed).Visibility=ViewStates.Gone;
        var menu=row.FindViewById(Resource.Id.activity_menu);
        menu.Visibility=actions.Offered(target).Length==0?ViewStates.Gone:ViewStates.Visible;
        menu.ContentDescription=string.Format(ui.GetString(Resource.String.notice_actions_for),item.Path??target.Pair.Definition.Name);
    }
    protected override void Menu(View anchor,Target target)
    {
        if(notices.RowsReady && !notices.working)actions.Menu(anchor,target);
    }
}
