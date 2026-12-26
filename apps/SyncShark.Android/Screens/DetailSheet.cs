using System;
using System.Threading;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.Color;
using Google.Android.Material.Shape;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Styles native dialogs and hosts sheet actions outside their scrolling content.</summary>
internal static class DetailSheet
{
    internal static ConfirmationSheet Confirmation(Context ui) => new(ui);

    private static void Outline(Context context,MaterialShapeDrawable surface) =>
        surface.SetStroke(context.Resources!.GetDimension(Resource.Dimension.shell_outline_width),
            MaterialColors.GetColor(context,Resource.Attribute.colorOutlineVariant,nameof(DetailSheet)));

    /// <summary>A sheet with X, title and sign on top, a middle that scrolls and its actions below. Without a sign it shows the fin.</summary>
    internal static BottomSheetDialog Create(Context ui, string? title, out LinearLayout body, out LinearLayout actions, Drawable? sign = null)
    {
        var sheet = new BottomSheetDialog(ui);
        var panel = LayoutInflater.From(sheet.Context)!.Inflate(Resource.Layout.detail_sheet,null)!;
        panel.FindViewById<TextView>(Resource.Id.sheet_title)!.Text = title;
        var close = panel.FindViewById<ImageButton>(Resource.Id.sheet_close)!;
        close.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Close));
        close.Click += (_,_) => sheet.Cancel();
        if (sign != null) panel.FindViewById<ImageView>(Resource.Id.sheet_sign)!.SetImageDrawable(sign);
        body = panel.FindViewById<LinearLayout>(Resource.Id.sheet_body)!;
        actions = panel.FindViewById<LinearLayout>(Resource.Id.sheet_actions)!;
        SetContent(sheet,panel);
        return sheet;
    }

    /// <summary>Shows a sheet that reads. It closes with its activity, and closing it cancels the token for the read.</summary>
    internal static CancellationToken ShowReading(ScreenActivity ui, BottomSheetDialog sheet)
    {
        var stop = new CancellationTokenSource();
        // Android does not close the sheet of an activity that ends, as it does when the phone is turned.
        var turned = ui.Token.Register(() => sheet.Dismiss());
        sheet.DismissEvent += (_, _) =>
        {
            turned.Dispose();
            stop.Cancel();
        };
        sheet.Show();
        return stop.Token;
    }

    /// <summary>The part above the actions that never scrolls.</summary>
    internal static FrameLayout Summary(BottomSheetDialog sheet)
    {
        var summary = sheet.FindViewById<FrameLayout>(Resource.Id.sheet_summary)!;
        summary.Visibility = ViewStates.Visible;
        return summary;
    }

    /// <summary>Two actions side by side, the main one at the end.</summary>
    internal static void Pair(LinearLayout actions, string cancel, Action onCancel, string main, Action onMain)
    {
        Add(cancel,Resource.Attribute.materialButtonStyle,onCancel);
        Add(main,Resource.Attribute.shellMainAction,onMain);

        void Add(string label, int style, Action act)
        {
            var button = Styled(actions.Context!,label,style);
            button.Click += (_,_) => act();
            Beside(actions,button);
        }
    }

    /// <summary>Adds a button or a text to a line whose parts are equally wide.</summary>
    internal static void Beside(LinearLayout line, TextView part)
    {
        int gap = line.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        // Half a line is narrow for a label at large text.
        if (part is Button) part.SetPaddingRelative(gap,part.PaddingTop,gap,part.PaddingBottom);
        var place = new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1);
        if (line.ChildCount > 0) place.MarginStart = gap;
        line.AddView(part,place);
    }

    /// <summary>A button that takes its look from one of the theme's button styles.</summary>
    internal static MaterialButton Styled(Context ui, string label, int style) => new(ui,null,style) { Text = label };

    internal static void SetContent(BottomSheetDialog sheet, View panel)
    {
        sheet.SetContentView(panel);
        // Collapsed, a panel taller than the peek height (large text) leaves its actions below the screen.
        sheet.Behavior.State=BottomSheetBehavior.StateExpanded;
        sheet.ShowEvent+=(_,_)=>{
            var container=(View)panel.Parent!;
            container.Post(()=>{
                if(container.Background is MaterialShapeDrawable surface)
                    Outline(container.Context!,surface);
            });
        };
    }
}
