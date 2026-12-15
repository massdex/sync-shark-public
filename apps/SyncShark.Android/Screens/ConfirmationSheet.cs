using System;
using Android.Content;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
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
        sheet=DetailSheet.Create(ui,ui.GetString(Resource.String.app_name),out body,out actions);
        actions.Orientation=Orientation.Vertical;
    }
    internal ConfirmationSheet SetTitle(int label) => SetTitle(ui.GetString(label));
    internal ConfirmationSheet SetTitle(string title)
    {
        sheet.FindViewById<TextView>(Resource.Id.sheet_title).Text=title;
        return this;
    }
    internal ConfirmationSheet SetMessage(int label) => SetMessage(ui.GetString(label));
    internal ConfirmationSheet SetMessage(string message) => SetView(new TextView(ui){Id=Id.Message,Text=message});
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
    internal ConfirmationSheet SetPositiveButton(int label,EventHandler click) => SetPositiveButton(ui.GetString(label),click);
    internal ConfirmationSheet SetPositiveButton(string label,EventHandler click) => Add(actions,Id.Button1,label,click);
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
    private ConfirmationSheet Add(LinearLayout parent,int id,string label,EventHandler click)
    {
        var button=new MaterialButton(ui){Id=id,Text=label};
        if(click!=null)button.Click+=(_,e)=>{click(sheet,e);sheet.Dismiss();};
        parent.AddView(button,ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.WrapContent);
        return this;
    }
    internal BottomSheetDialog Dialog => sheet;
    internal BottomSheetDialog Show()
    {
        sheet.Show();
        return sheet;
    }
}
