using System;
using System.Collections.Generic;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Updates the leading rows of a column by stable key; unchanged models keep their bound view and focus.</summary>
internal sealed class StableRows<TKey, T>(LinearLayout column, Func<T,TKey> key, Func<T,View> create, Action<View,T> bind) where TKey : notnull
{
    private Dictionary<TKey,(View View,T Model)> rows = new();

    internal void Update(IReadOnlyList<T> items)
    {
        var scroll = column.Parent as ScrollView;
        var next = new Dictionary<TKey,(View View,T Model)>(items.Count);
        foreach (var item in items) {
            var id = key(item);
            bool exists = rows.TryGetValue(id,out var old);
            var view = exists ? old.View : create(item);
            if (!exists || !EqualityComparer<T>.Default.Equals(old.Model,item)) bind(view,item);
            next.Add(id,(view,item));
        }
        foreach (var old in rows) if (!next.ContainsKey(old.Key)) column.RemoveView(old.Value.View);
        // Removed children are gone, but survivors still have their pre-layout coordinates.
        var anchor = FirstVisible(scroll);
        var inset = anchor?.Top - scroll?.ScrollY;
        for (int i = 0; i < items.Count; i++) {
            var view = next[key(items[i])].View;
            if (column.GetChildAt(i) == view) continue;
            var focus = view.FindFocus();
            if (view.Parent == column) column.RemoveView(view);
            column.AddView(view,i);
            focus?.RequestFocus();
        }
        rows = next;
        if (anchor != null && scroll != null && inset is {} offset && anchor.Parent == column && column.IsLayoutRequested)
            AndroidX.Core.View.OneShotPreDrawListener.Add(column,new Java.Lang.Runnable(() => {
                if (anchor.Parent == column) scroll.ScrollTo(0,anchor.Top - offset);
            }));
    }
    private View? FirstVisible(ScrollView? scroll)
    {
        if (scroll == null) return null;
        for (int i = 0; i < column.ChildCount; i++) {
            var child = column.GetChildAt(i)!;
            if (child.Bottom > scroll.ScrollY) return child;
        }
        return null;
    }
}
