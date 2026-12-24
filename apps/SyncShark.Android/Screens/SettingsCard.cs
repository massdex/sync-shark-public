#nullable enable
using System;
using System.Linq;
using Android.Views;
using Android.Widget;
using Google.Android.Material.MaterialSwitch;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Builds the cards of Settings and Health Check and what stands in them.</summary>
internal static class SettingsCard
{
    /// <summary>A card at the end of the page.</summary>
    internal static View Card(ScreenActivity ui, string? title)
    {
        var card = ui.LayoutInflater.Inflate(Resource.Layout.card, ui.Page, false)!;
        card.FindViewById<TextView>(Resource.Id.card_title)!.Text = title;
        ui.Page.AddView(card);
        return card;
    }

    /// <summary>A row of a card: a name, a line below it, and the sign of what a tap does. Without an action it only tells.</summary>
    internal static View Row(LinearLayout card, string title, string? detail, string? sign = null, Action? act = null)
    {
        var row = ListRow.Create(card);
        row.SetPadding(0, 0, 0, 0); // The card has the distance to its edge.
        row.FindViewById(Resource.Id.row_icon)!.Visibility = ViewStates.Gone;
        var line = row.FindViewById<TextView>(Resource.Id.row_detail)!;
        line.SetMaxLines(int.MaxValue);
        if (sign != null)
        {
            var size = row.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_icon_size);
            ListRow.Trailing(row).AddView(new ImageView(card.Context) { ImageTintList = line.TextColors },
                new FrameLayout.LayoutParams(size, size) { MarginStart = row.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap) });
        }
        if (act != null)
        {
            row.Focusable = true;
            row.Click += (_, _) => act();
        }
        Say(row, title, detail, sign);
        card.AddView(row);
        return row;
    }

    /// <summary>Gives a row of <see cref="Row"/> other words, or another sign in the place of its first one.</summary>
    internal static void Say(View row, string title, string? detail, string? sign)
    {
        ListRow.Bind(row, 0, title, detail);
        row.FindViewById(Resource.Id.row_detail)!.Visibility = string.IsNullOrEmpty(detail) ? ViewStates.Gone : ViewStates.Visible;
        if (sign != null) ((ImageView)ListRow.Trailing(row).GetChildAt(0)!).SetImageDrawable(ActivityIcon.Sign(row.Context!, sign));
    }

    /// <summary>A text of a card that is no row.</summary>
    internal static TextView Note(LinearLayout card, string text)
    {
        var note = new TextView(card.Context) { Text = text };
        note.SetTextAppearance(Resource.Style.RowText);
        note.SetPadding(0, 0, 0, card.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap));
        card.AddView(note);
        return note;
    }

    /// <summary>A switch with its line below it.</summary>
    internal static void Switch(LinearLayout card, int hint, MaterialSwitch choice)
    {
        choice.SetTextAppearance(Resource.Style.RowLabel);
        card.AddView(choice);
        Note(card, card.Context!.GetString(hint));
    }

    /// <summary>A row with the present value, which opens a menu of all of them.</summary>
    internal static void Choice<T>(LinearLayout card, string title, T[] values, T current, Func<T, string> label, Action<T> select) where T : struct, Enum
    {
        View row = null!;
        row = Row(card, title, label(current), GlyphPaths.Down, () => ChoiceMenu.Show(row, values.Select(v => (v, label(v))).ToArray(), current, value =>
        {
            if (!value.Equals(current)) select(value);
        }));
    }
}
