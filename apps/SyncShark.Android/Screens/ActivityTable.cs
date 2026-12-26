using System;
using System.Collections.Generic;
using System.Linq;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Recycles the shared Activity and Notices rows, retaining their visible anchor and overflow target.</summary>
internal abstract class ActivityTable<T,TKey>(ScreenActivity ui,Action<T> detail) : BaseAdapter<T> where T:class
{
    protected IReadOnlyList<T> items=[];
    public override int Count=>items.Count;
    public override T this[int position]=>items[position];
    public override long GetItemId(int position)=>position;
    internal void Update(ListView list,IReadOnlyList<T> rows)
    {
        var first=list.FirstVisiblePosition;var top=list.GetChildAt(0)?.Top??0;
        var anchor=first>=0 && first<items.Count?items[first]:null;
        items=rows;NotifyDataSetChanged();
        if(anchor==null || items.Count==0)return;
        var key=Key(anchor);
        var last = Count - 1;
        int index=Enumerable.Range(0,Count).FirstOrDefault(i=>EqualityComparer<TKey>.Default.Equals(Key(items[i]),key),Math.Min(first,last));
        list.SetSelectionFromTop(index,top);
    }
    protected abstract TKey Key(T entry);
    protected abstract void Bind(View row,T entry);
    protected abstract void Menu(View anchor,T entry);
    // ListView virtualizes both lists; each recycled slot reconciles just its displayed row.
    private sealed class Slot(StableRows<TKey,T> rows) : Java.Lang.Object
    { internal readonly StableRows<TKey,T> Rows=rows; }
    public override View GetView(int position,View recycled,ViewGroup parent)
    {
        var column=recycled as LinearLayout ?? new LinearLayout(ui){Orientation=Orientation.Vertical};
        if(column.Tag is not Slot slot) {
            var row=Create(column);column.Tag=slot=new(new(column,Key,_=>row,(view,entry)=>{view.Tag=new Bound(entry);Bind(view,entry);}));
        }
        slot.Rows.Update([items[position]]);return column;
    }
    private View Create(ViewGroup column)
    {
        var row=ListRow.Create(column);
        var icon=row.FindViewById<ImageView>(Resource.Id.row_icon);
        var layout=icon.LayoutParameters;
        layout.Width=layout.Height=ui.Resources.GetDimensionPixelSize(Resource.Dimension.activity_icon_size);
        icon.LayoutParameters=layout;
        var title=row.FindViewById<TextView>(Resource.Id.row_title);
        title.SetTextAppearance(Resource.Style.ActivityTitle);
        var operation=row.FindViewById<TextView>(Resource.Id.row_detail);
        operation.SetTextAppearance(Resource.Style.ActivityOperation);
        operation.SetMaxLines(int.MaxValue); operation.Ellipsize=null;
        ((LinearLayout.LayoutParams)operation.LayoutParameters).TopMargin=ui.Resources.GetDimensionPixelSize(Resource.Dimension.row_text_gap);
        title.SetSingleLine(); title.Ellipsize=global::Android.Text.TextUtils.TruncateAt.End;
        ui.LayoutInflater.Inflate(Resource.Layout.activity_pair,(ViewGroup)title.Parent,true);
        var slot=ListRow.Trailing(row); ui.LayoutInflater.Inflate(Resource.Layout.activity_row,slot,true);
        var menu=row.FindViewById(Resource.Id.activity_menu);
        row.Click+=(_,_)=>detail(((Bound)row.Tag).Entry);
        menu.Click+=(_,_)=>Menu(menu,((Bound)row.Tag).Entry);
        return row;
    }
    private sealed class Bound(T entry) : Java.Lang.Object { internal readonly T Entry=entry; }
}
