using System;
using System.Collections.Generic;
using System.Linq;
using Android.Views;
using Android.Widget;
using Line = (string Path, SyncShark.Cli.Shared.Api.FolderChild? Child, int Depth, bool Opens, Android.Views.View? Own);

namespace SyncShark.Android.Screens;

/// <summary>Folders and files as one flat list that builds only the lines on screen. A line shows a child, or it brings its own view: a name field, a loader or a reason.</summary>
internal sealed class FolderLines : BaseAdapter<Line>
{
    private readonly ListView list;
    private readonly Func<ViewGroup,bool,View> create;
    private readonly Action<View,Line> bind;
    private Line[] lines = [];
    /// <summary>Fills the list; <paramref name="create"/> is told whether a tap opens the row, and such rows are used again only for each other.</summary>
    internal FolderLines(ListView list,Func<ViewGroup,bool,View> create,Action<View,Line> bind)
    {
        this.list = list; this.create = create; this.bind = bind;
        list.Divider = null; list.DividerHeight = 0; list.ItemsCanFocus = true; list.NestedScrollingEnabled = true;
        list.Adapter = this;
    }
    public override int Count => lines.Length;
    public override Line this[int position] => lines[position];
    // Android keeps a view with a passing state, with its text, cursor and focus, for the line with the same number. Only an own view needs that; the other numbers just may not meet its.
    public override bool HasStableIds => true;
    public override long GetItemId(int position) => lines[position].Own?.Id ?? -1L-position;
    public override int ViewTypeCount => 3;
    public override int GetItemViewType(int position) => lines[position] switch { { Own: not null } => 2, { Opens: true } => 1, _ => 0 };

    /// <summary>Shows these lines; the place in the list stays. A line with the view <paramref name="held"/> stays where it is on screen, and is brought there when it is new.</summary>
    internal void Update(Line[] next,View? held = null)
    {
        var before = lines.Select(line => line.Own).OfType<View>().ToHashSet(); var now = next.Select(line => line.Own).OfType<View>().ToHashSet();
        foreach (var own in before.Except(now)) { own.FindFocus()?.ClearFocus(); own.HasTransientState = false; }
        foreach (var own in now.Except(before)) { if (own.Id == View.NoId) own.Id = View.GenerateViewId(); own.HasTransientState = true; }
        // The held line also becomes the selected one: with a hardware keyboard Android gives the focus to that line at every layout.
        int at = held == null ? -1 : Array.FindIndex(next,line => line.Own == held); bool shown = held?.Parent == list; int top = shown ? held!.Top : list.GetChildAt(at-list.FirstVisiblePosition)?.Top ?? 0;
        bool hold = at >= 0 && (shown || !before.Contains(held!));
        lines = next; NotifyDataSetChanged();
        if (hold) list.SetSelectionFromTop(at,top);
    }
    /// <summary>Makes the list as high as its lines, and at most as high as the page around it. A list inside a page that scrolls gets no limit from Android.</summary>
    internal void Fit(int page)
    {
        if (page == 0 || !list.IsAttachedToWindow) return; // The page calls again when it has its height.
        if (list.ChildCount < Count && list.Height != page) {
            list.Measure(View.MeasureSpec.MakeMeasureSpec(list.Width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(page,MeasureSpecMode.Exactly));
            list.Layout(list.Left,list.Top,list.Right,list.Top+page);
        }
        int whole = (list.GetChildAt(Count-1)?.Bottom ?? 0)-(list.GetChildAt(0)?.Top ?? 0);
        int height = list.ChildCount < Count ? page : Math.Min(page,whole);
        var place = list.LayoutParameters!; if (place.Height == height && list.Height == height) return;
        place.Height = height; list.RequestLayout();
    }

    public override View GetView(int position,View? convertView,ViewGroup? parent)
    {
        var line = lines[position]; if (line.Own is {} own) return own;
        var row = convertView ?? create(parent!,line.Opens); bind(row,line); return row;
    }
}
