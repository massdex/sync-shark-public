using System.Linq;
using Android.Views;
using Android.Widget;
using AndroidX.ViewPager.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Native page slots; only the selected destination owns the visible content and its reader.</summary>
internal sealed class PeerPagerAdapter(View content, int count) : PagerAdapter
{
    private readonly FrameLayout[] pages = Enumerable.Repeat(content.Context,count).Select(context => new FrameLayout(context)).ToArray();
    public override int Count => pages.Length;
    public override bool IsViewFromObject(View view, Java.Lang.Object value) => view == value;
    public override Java.Lang.Object InstantiateItem(ViewGroup container,int position)
    {
        container.AddView(pages[position]); return pages[position];
    }
    public override void DestroyItem(ViewGroup container,int position,Java.Lang.Object value) => container.RemoveView((View)value);
    internal void Display(int position)
    {
        if (content.Parent == pages[position]) return;
        (content.Parent as ViewGroup)?.RemoveView(content);
        pages[position].AddView(content);
    }
}
