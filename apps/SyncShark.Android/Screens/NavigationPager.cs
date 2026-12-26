using System;
using System.Linq;
using Android.Views;
using Android.Widget;
using AndroidX.ViewPager.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Horizontal navigation inside peer content; vertical scrolling, editing and system edges stay with their owners.</summary>
internal sealed class NavigationPager : ViewPager
{
    private readonly Func<bool> allowed;
    private bool reserved;
    internal NavigationPager(FrameLayout frame, View[] pages, int initial, Action<int> selected, Func<bool> allowed)
        : base(frame.Context!)
    {
        this.allowed = allowed;
        frame.RemoveAllViews(); frame.AddView(this);
        OffscreenPageLimit = pages.Length;
        Adapter = new PeerPagerAdapter(pages); SetCurrentItem(initial,false);
        PageSelected += (_,e) => selected(e.Position);
    }
    internal NavigationPager(FrameLayout frame, View form, int count, int initial, Action<int> selected, Func<bool> allowed)
        : base(frame.Context!)
    {
        this.allowed = allowed;
        frame.RemoveView(form); frame.AddView(this);
        var pages = Enumerable.Repeat(form.Context!,count).Select(context => new FrameLayout(context)).ToArray();
        Adapter = new PeerPagerAdapter(pages); SetCurrentItem(initial,false); Display(initial);
        PageSelected += (_,e) => { selected(e.Position); Display(e.Position); };
        void Display(int position)
        {
            if (form.Parent == pages[position]) return;
            (form.Parent as ViewGroup)?.RemoveView(form);
            pages[position].AddView(form);
        }
    }

    public override bool OnInterceptTouchEvent(MotionEvent? e)
    {
        if (e!.ActionMasked == MotionEventActions.Down) {
            var edge = RootWindowInsets?.SystemGestureInsets;
            var slop = ViewConfiguration.Get(Context!)!.ScaledEdgeSlop;
            reserved = !allowed() || e.GetX() < Math.Max(slop,edge?.Left ?? slop) || Width-e.GetX() < Math.Max(slop,edge?.Right ?? slop)
                || FindFocus() is EditText { HasSelection:true } || OnInput(this,e.RawX,e.RawY);
        }
        return !reserved && base.OnInterceptTouchEvent(e);
    }
    public override bool OnTouchEvent(MotionEvent? e) => !reserved && base.OnTouchEvent(e);
    private static bool OnInput(View view,float x,float y)
    {
        if (!view.IsShown) return false;
        using var bounds = new global::Android.Graphics.Rect(); if (!view.GetGlobalVisibleRect(bounds) || !bounds.Contains((int)x,(int)y)) return false;
        if (view is EditText or HorizontalScrollView or SeekBar) return true;
        if (view is ViewGroup group) for (int i=group.ChildCount-1;i>=0;i--) if (OnInput(group.GetChildAt(i)!,x,y)) return true;
        return false;
    }
}
