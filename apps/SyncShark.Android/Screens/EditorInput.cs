using Android.Widget;
using Google.Android.Material.TextField;

namespace SyncShark.Android.Screens;

/// <summary>Builds the labelled text fields shared by the editor, filters and rename confirmation.</summary>
internal static class EditorInput
{
    internal static EditText Add(ScreenActivity ui,LinearLayout parent,string label,string value,bool single=true)
    {
        var box=(TextInputLayout)ui.LayoutInflater.Inflate(Resource.Layout.editor_text_field,parent,false)!;
        box.Hint=label;
        var field=box.FindViewById<TextInputEditText>(Resource.Id.editor_input)!;
        field.SetSingleLine(single); field.Text=value;
        // A repeated form row has no independent saved value: its enclosing draft/preview owns it.
        field.SaveEnabled=false; box.SaveEnabled=false;
        parent.AddView(box); return field;
    }
}
