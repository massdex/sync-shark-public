using System;
using Android.Content;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using SyncShark.Host.Presentation;
using Id = global::Android.Resource.Id;

namespace SyncShark.Android.Screens;

/// <summary>Builds confirmations in the same sheet as details, retaining the standard message and action IDs.</summary>
internal sealed class ConfirmationSheet
{
    private readonly BottomSheetDialog sheet;
    private readonly LinearLayout body, actions;
    private readonly Context ui;

    internal ConfirmationSheet(Context context)
    {
        ui=context;
        sheet=DetailSheet.Create(ui,null,out body,out actions);
        // A question is answered by its buttons.
        sheet.FindViewById(Resource.Id.sheet_close)!.Visibility=ViewStates.Gone;
        actions.Orientation=Orientation.Vertical;
    }
    internal ConfirmationSheet SetTitle(int label) => SetTitle(ui.GetString(label));
    internal ConfirmationSheet SetTitle(string title)
    {
        sheet.FindViewById<TextView>(Resource.Id.sheet_title)!.Text=title;
        return this;
    }
    internal ConfirmationSheet SetMessage(int label) => SetMessage(ui.GetString(label));
    internal ConfirmationSheet SetMessage(string message) => SetView(new TextView(ui){Id=Id.Message,Text=message});
    /// <summary>What must stay in view beside the buttons while the text scrolls.</summary>
    internal ConfirmationSheet SetSummary(View content)
    {
        DetailSheet.Summary(sheet).AddView(content);
        return this;
    }
    internal ConfirmationSheet SetView(View content)
    {
        body.AddView(content);
        return this;
    }
    internal ConfirmationSheet SetCancelable(bool value)
    {
        sheet.SetCancelable(value);
        return this;
    }
    internal ConfirmationSheet SetPositiveButton(int label,EventHandler click,bool danger=false) => SetPositiveButton(ui.GetString(label),click,danger);
    /// <summary>The main action, on top whatever the order of the calls. <paramref name="danger"/> is for one that removes a copy: red words and the bin sign, no fill, and the red bin beside the title.</summary>
    internal ConfirmationSheet SetPositiveButton(string label,EventHandler? click,bool danger=false)
    {
        var button=DetailSheet.Styled(ui,label,danger?Resource.Attribute.shellDangerAction:Resource.Attribute.shellMainAction);
        if(danger){
            button.Icon=ActivityIcon.Sign(ui,GlyphPaths.Discard);
            var sign=sheet.FindViewById<ImageView>(Resource.Id.sheet_sign)!;
            sign.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Discard)); sign.ImageTintList=button.IconTint;
        }
        return Add(actions,Id.Button1,button,click,0);
    }
    internal ConfirmationSheet SetNegativeButton(int label,EventHandler click) => SetNegativeButton(ui.GetString(label),click);
    internal ConfirmationSheet SetNegativeButton(string label,EventHandler click) => Add(actions,Id.Button2,label,click);
    internal ConfirmationSheet SetNeutralButton(int label,EventHandler click) => SetNeutralButton(ui.GetString(label),click);
    internal ConfirmationSheet SetNeutralButton(string label,EventHandler click) => Add(actions,Id.Button3,label,click);
    internal ConfirmationSheet SetItems(string[] labels,Action<int> choose)
    {
        foreach(var (index,label) in System.Linq.Enumerable.Index(labels))
            Add(body,View.NoId,label,(_,_)=>choose(index));
        return this;
    }
    private ConfirmationSheet Add(LinearLayout parent,int id,string label,EventHandler click) =>
        Add(parent,id,DetailSheet.Styled(ui,label,Resource.Attribute.materialButtonStyle),click,parent.ChildCount);
    private ConfirmationSheet Add(LinearLayout parent,int id,Button button,EventHandler? click,int position)
    {
        button.Id=id;
        if(click!=null)button.Click+=(_,e)=>{click(sheet,e);sheet.Dismiss();};
        parent.AddView(button,position,new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.WrapContent)
            {TopMargin=ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap)});
        return this;
    }
    internal BottomSheetDialog Dialog => sheet;
    internal BottomSheetDialog Show()
    {
        sheet.Show();
        return sheet;
    }
}
