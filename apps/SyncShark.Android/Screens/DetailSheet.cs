using Android.Content;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Color;
using Google.Android.Material.Shape;

namespace SyncShark.Android.Screens;

/// <summary>Styles native dialogs and hosts sheet actions outside their scrolling content.</summary>
internal static class DetailSheet
{
    internal static Google.Android.Material.Dialog.MaterialAlertDialogBuilder Confirmation(Context ui)
    {
        var builder=new Google.Android.Material.Dialog.MaterialAlertDialogBuilder(ui);
        if(builder.Background is MaterialShapeDrawable surface) Outline(ui,surface);
        return builder;
    }
    internal static void Destructive(Button action) =>
        action.SetTextColor(new global::Android.Graphics.Color(MaterialColors.GetColor(action.Context,Resource.Attribute.colorError,nameof(DetailSheet))));
    private static void Outline(Context context,MaterialShapeDrawable surface) =>
        surface.SetStroke(context.Resources.GetDimension(Resource.Dimension.shell_outline_width),
            MaterialColors.GetColor(context,Resource.Attribute.colorOutlineVariant,nameof(DetailSheet)));
    internal static BottomSheetDialog Create(Context ui, string title, out LinearLayout body, out LinearLayout actions)
    {
        var sheet = new BottomSheetDialog(ui);
        var panel = LayoutInflater.From(sheet.Context).Inflate(Resource.Layout.detail_sheet,null);
        panel.FindViewById<TextView>(Resource.Id.sheet_title).Text = title;
        body = panel.FindViewById<LinearLayout>(Resource.Id.sheet_body);
        actions = panel.FindViewById<LinearLayout>(Resource.Id.sheet_actions);
        SetContent(sheet,panel);
        return sheet;
    }
    internal static void SetContent(BottomSheetDialog sheet, View panel)
    {
        sheet.SetContentView(panel);
        // Collapsed, a panel taller than the peek height (large text) leaves its actions below the screen.
        sheet.Behavior.State=BottomSheetBehavior.StateExpanded;
        sheet.ShowEvent+=(_,_)=>{
            var container=(View)panel.Parent;
            container.Post(()=>{
                if(container.Background is MaterialShapeDrawable surface)
                    Outline(container.Context,surface);
            });
        };
    }
}
