using System;
using Android.Views;
using Android.Widget;
using AndroidX.ViewPager.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Horizontal navigation inside peer content; vertical scrolling, editing and system edges stay with their owners.</summary>
internal sealed class NavigationPager : ViewPager
{
    private readonly Func<bool> allowed;
    private bool reserved;
    internal NavigationPager(FrameLayout frame, View content, int count, int initial, Action<int> selected, Func<bool> allowed)
        : base(frame.Context)
    {
        this.allowed = allowed;
        frame.RemoveView(content); frame.AddView(this);
        var pages = new PeerPagerAdapter(content,count);
        Adapter = pages; SetCurrentItem(initial,false); pages.Display(initial);
        PageSelected += (_,e) => { selected(e.Position); pages.Display(e.Position); };
    }
    public override bool OnInterceptTouchEvent(MotionEvent e)
    {
        if (e.ActionMasked == MotionEventActions.Down) {
            var edge = RootWindowInsets?.SystemGestureInsets;
            var slop = ViewConfiguration.Get(Context).ScaledEdgeSlop;
            reserved = !allowed() || e.GetX() < Math.Max(slop,edge?.Left ?? slop) || Width-e.GetX() < Math.Max(slop,edge?.Right ?? slop)
                || FindFocus() is EditText { HasSelection:true } || OnInput(this,e.RawX,e.RawY);
        }
        return !reserved && base.OnInterceptTouchEvent(e);
    }
    public override bool OnTouchEvent(MotionEvent e) => !reserved && base.OnTouchEvent(e);
    private static bool OnInput(View view,float x,float y)
    {
        if (!view.IsShown) return false;
        using var bounds = new global::Android.Graphics.Rect(); if (!view.GetGlobalVisibleRect(bounds) || !bounds.Contains((int)x,(int)y)) return false;
        if (view is EditText or HorizontalScrollView or SeekBar) return true;
        if (view is ViewGroup group) for (int i=group.ChildCount-1;i>=0;i--) if (OnInput(group.GetChildAt(i),x,y)) return true;
        return false;
    }
}
