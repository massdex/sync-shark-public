using System.IO;
using System.Linq;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
using NoticeKeys = SyncShark.Core.Contracts.NoticeKeys;

namespace SyncShark.Android.Screens;

/// <summary>Shows notices through Activity's table, always binding the owning pair with the action target, and opens one of them.</summary>
internal sealed class NoticeRows(ScreenActivity ui,Notices notices,NoticeActions actions)
    : ActivityTable<NoticeRows.Target,(string,string?,string?)>(ui,target=>Open(ui,notices,actions,target))
{
    internal sealed record Target(PairInfo Pair,ItemInfo Item)
    {
        internal string Title=>Path.GetFileName(Item.Path) is {Length:>0} name?name:ClientText.Get(ClientKey.Notices);
        // As Activity records it, so that the item has the same sign on both pages.
        internal RunLine Line=>new(0,null,null,null,new(string.IsNullOrEmpty(Item.Path) ? RunEventKind.Stage : RunEventKind.Effect,string.Empty,Item.Path ?? string.Empty,string.Empty,string.Empty) {IsFolder=Item.IsFolder});
        internal bool Informs=>NoticeKeys.Informs(Item.Code ?? string.Empty);
    }
    protected override (string,string?,string?) Key(Target target)=>(target.Pair.Definition.Id,target.Item.Path,target.Item.Code);
    protected override void Bind(View row,Target target)
    {
        var item=target.Item;
        ListRow.Bind(row,ActivityIcon.Item(ui,target.Line,true),target.Title,RunEventText.ShortReason(item.Code,ui.Words.Device) ?? item.Text);
        row.FindViewById<ImageView>(Resource.Id.row_icon)!.ImageTintList=null;
        PathLabel.Show(row.FindViewById<TextView>(Resource.Id.row_title)!,target.Title);
        ActivityRows.Reason(row,!target.Informs && item.Code!=global::SyncShark.Core.Contracts.Text.MutedItemCode);
        ListRow.Facts(row,target.Pair.Definition.Name,null,null,ActivityIcon.Sign(ui,GlyphPaths.Next));
        row.FindViewById(Resource.Id.row_completed)!.Visibility=ViewStates.Gone;
        var menu=row.FindViewById(Resource.Id.activity_menu)!;
        menu.Visibility=actions.Offered(target).Length==0?ViewStates.Gone:ViewStates.Visible;
        menu.ContentDescription=string.Format(ui.GetString(Resource.String.notice_actions_for),item.Path??target.Pair.Definition.Name);
    }
    protected override void Menu(View anchor,Target target)
    {
        if(notices.RowsReady && !notices.working)actions.Menu(anchor,target);
    }

    // One function: whether the bin refused the version decides the facts, the buttons and how they stand in the one sheet, which every button closes.
    private static void Open(ScreenActivity ui,Notices notices,NoticeActions actions,Target target)
    {
        if(!notices.RowsReady || notices.working)return;
        var item=target.Item; var pair=target.Pair.Definition;
        var sheet=DetailSheet.Create(ui,target.Title,out var body,out var buttons,ActivityIcon.Item(ui,target.Line,false));
        foreach(var text in new[]{item.Text,item.Detail}.OfType<string>().Where(said=>said.Length!=0))ActivityView.Paragraph(body,text);
        ActivityView.Field(body,ClientText.Get(ClientKey.Pair),pair.Name);
        if(ui.Away!=null) { // Its folders are not places of this phone.
            ActivityView.Field(body,ClientText.Get(ClientKey.RelativePathTitle),item.Path);
            sheet.Show();
            return;
        }
        bool refused=actions.Refused(target);
        // Only a row with a path offers to delete its version.
        if(refused)ActivityView.Field(body,ClientText.Format(ClientKey.OnThisDevice,ui.GetString(Resource.String.phone)),ActivityView.DevicePlace(ui,pair,item.Path ?? string.Empty));
        else if(!string.IsNullOrEmpty(item.Path))ActivityView.Places(ui,body,pair,item.Path);
        if(target.Informs && !item.Appeared())ActivityView.Paragraph(body,ClientText.Get(ClientKey.NoticeNoAction),true);

        // The other actions stay in the menu of the row.
        NoticeAction[] shown=refused ? [NoticeAction.Retry,NoticeAction.Delete] : [NoticeAction.UseThisVersion,NoticeAction.ChooseDevice,NoticeAction.ChooseDropbox,NoticeAction.Ignore,NoticeAction.Retry];
        var offered=actions.Offered(target);
        shown=shown.Where(choice=>offered.Contains(choice)).ToArray();
        bool stacked=refused || shown.Any(choice=>choice.Label==ClientKey.UseThisVersion);
        if(stacked)buttons.Orientation=Orientation.Vertical;
        foreach(var choice in shown) {
            var button=Button(choice);
            if(!stacked)DetailSheet.Beside(buttons,button);
            else buttons.AddView(button,new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.WrapContent) {TopMargin=ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap)});
        }
        sheet.Show();

        MaterialButton Button(NoticeAction choice)
        {
            bool delete=choice==NoticeAction.Delete;
            var button=DetailSheet.Styled(ui,actions.Label(choice,target),delete ? Resource.Attribute.shellDangerAction : choice==NoticeAction.Retry ? Resource.Attribute.shellMainAction : Resource.Attribute.materialButtonStyle);
            button.Enabled=choice!=NoticeAction.Retry || !actions.WithoutRetry().Contains(pair.Id);
            if(delete)button.Icon=ActivityIcon.Sign(ui,GlyphPaths.Discard);
            if(choice==NoticeAction.Ignore) {
                string label=button.Text!, hint=ClientText.Get(ClientKey.IgnoreHint);
                var words=new SpannableString(label+"\n"+hint);
                words.SetSpan(new TextAppearanceSpan(ui,Resource.Style.RowText),label.Length+1,words.Length(),SpanTypes.ExclusiveExclusive);
                button.TextFormatted=words;
            }
            button.Click+=(_,_)=>{ sheet.Dismiss(); actions.Start([target],false,choice); };
            return button;
        }
    }
}
