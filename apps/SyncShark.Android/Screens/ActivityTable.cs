using System;
using System.Collections.Generic;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Recycles the shared Activity, Notices and Files rows, and keeps the row the user is reading in its place.</summary>
internal abstract class ActivityTable<T,TKey>(ScreenActivity ui,Action<T> detail) : BaseAdapter<T> where TKey:notnull where T:class
{
    protected IReadOnlyList<T> items=[];
    public override int Count=>items.Count;
    public override T this[int position]=>items[position];
    public override long GetItemId(int position)=>position;
    internal void Update(ListView list,IReadOnlyList<T> rows)
    {
        int first=list.FirstVisiblePosition;
        if(first<items.Count && rows.Count!=0)
            Show(list,rows,Kept(list,rows)??(first<rows.Count ? first : rows.Count-1,list.GetChildAt(0)?.Top??0));
        else {
            items=rows;
            NotifyDataSetChanged();
        }
    }
    protected void Show(ListView list,IReadOnlyList<T> rows,(int Index,int Top) place)
    {
        items=rows;
        NotifyDataSetChanged();
        list.SetSelectionFromTop(place.Index,place.Top);
    }
    /// <summary>Where the first row on screen that is still among the new rows stands; null when none is.</summary>
    protected (int Index,int Top)? Kept(ListView list,IReadOnlyList<T> rows)
    {
        var positions=new Dictionary<TKey,int>(rows.Count);
        for(int i=0;i<rows.Count;i++) positions.TryAdd(Key(rows[i]),i);
        int first=list.FirstVisiblePosition;
        for(int i=first;i<items.Count && i<=list.LastVisiblePosition;i++)
            if(positions.TryGetValue(Key(items[i]),out var index)) return (index,list.GetChildAt(i-first)!.Top);
        return null;
    }
    protected abstract TKey Key(T entry);
    protected abstract void Bind(View row,T entry);
    protected abstract void Menu(View anchor,T entry);
    public override View GetView(int position,View? recycled,ViewGroup? parent)
    {
        if(recycled is not LinearLayout column) {
            column=new LinearLayout(ui){Orientation=Orientation.Vertical};
            column.AddView(Create(column));
        }
        var row=column.GetChildAt(0)!;
        var entry=items[position];
        if(row.Tag is not Bound bound || !EqualityComparer<T>.Default.Equals(bound.Entry,entry)) {
            row.Tag=new Bound(entry);
            Bind(row,entry);
        }
        return column;
    }
    private View Create(ViewGroup column)
    {
        var row=ListRow.Create(column); var resources=ui.Resources!;
        row.SetMinimumHeight(resources.GetDimensionPixelSize(Resource.Dimension.row_height));
        // The dots bring their own space to the edge.
        row.SetPaddingRelative(row.PaddingStart,row.PaddingTop,0,row.PaddingBottom);
        var title=row.FindViewById<TextView>(Resource.Id.row_title)!;
        title.SetTextAppearance(Resource.Style.RowTitle);
        var operation=row.FindViewById<TextView>(Resource.Id.row_detail)!;
        operation.SetMaxLines(int.MaxValue); operation.Ellipsize=null;
        ((LinearLayout.LayoutParams)operation.LayoutParameters!).TopMargin=resources.GetDimensionPixelSize(Resource.Dimension.row_text_gap);
        title.SetSingleLine(); title.Ellipsize=global::Android.Text.TextUtils.TruncateAt.End;
        var slot=ListRow.Trailing(row); ui.LayoutInflater.Inflate(Resource.Layout.activity_row,slot,true);
        var menu=row.FindViewById(Resource.Id.activity_menu)!;
        row.Click+=(_,_)=>{ if(Entry(row) is {} entry) detail(entry); };
        menu.Click+=(_,_)=>{ if(Entry(row) is {} entry) Menu(menu,entry); };
        return row;
    }
    /// <summary>What a row shows, on which every press acts: until the next layout a position already means the new list.</summary>
    protected static T? Entry(View row)=>(row.Tag as Bound)?.Entry;
    private sealed class Bound(T entry) : Java.Lang.Object { internal readonly T Entry=entry; }
}
