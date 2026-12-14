using System;
using Android.Widget;
using Google.Android.Material.TextField;

namespace SyncShark.Android.Screens;

/// <summary>A labelled Material dropdown for a fixed set of choices supplied by the host or shared presentation.</summary>
internal sealed class EditorChoice
{
    internal int Index { get; private set; }
    internal event Action Changed;
    internal EditorChoice(ScreenActivity ui,LinearLayout parent,string label,string[] values,int initial)
    {
        var box=ui.LayoutInflater.Inflate(Resource.Layout.editor_choice,parent,false);
        var input=box.FindViewById<MaterialAutoCompleteTextView>(Resource.Id.choice_input);
        box.FindViewById<TextInputLayout>(Resource.Id.choice_box).Hint=label;
        input.SetDropDownBackgroundResource(Resource.Drawable.popup_surface);
        input.Adapter=new ArrayAdapter<string>(ui,global::Android.Resource.Layout.SimpleDropDownItem1Line,values);
        Index=values.Length == 0 ? -1 : initial >= 0 ? initial : 0;
        if(Index>=0) input.SetText(values[Index],false);
        input.ItemClick+=(_,e)=>{Index=e.Position; Changed?.Invoke();}; parent.AddView(box);
    }
}
