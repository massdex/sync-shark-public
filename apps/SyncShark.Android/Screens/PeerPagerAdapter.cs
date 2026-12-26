using Android.Views;
using AndroidX.ViewPager.Widget;

namespace SyncShark.Android.Screens;

/// <summary>Native page slots; each destination owns one content view for the lifetime of the pager.</summary>
internal sealed class PeerPagerAdapter(View[] pages) : PagerAdapter
{
    public override int Count => pages.Length;
    public override bool IsViewFromObject(View view, Java.Lang.Object value) => view == value;
    public override Java.Lang.Object InstantiateItem(ViewGroup container,int position)
    {
        container.AddView(pages[position]); return pages[position];
    }
    public override void DestroyItem(ViewGroup container,int position,Java.Lang.Object value) => container.RemoveView((View)value);
}
