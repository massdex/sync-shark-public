using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.AppBar;

namespace SyncShark.Android.Screens;

/// <summary>The head of the Files page, which stands still or leaves with the list, with the pin that saves this choice.</summary>
internal sealed class FilesHead(ScreenActivity ui)
{
    private bool? pinned; // the head's saved choice; null until it is read, and shown as pinned
    private AppBarLayout head=null!;
    private ImageButton pin=null!;

    internal void Build(View root)
    {
        head=root.FindViewById<AppBarLayout>(Resource.Id.files_head)!; var earlier=pin; pin=root.FindViewById<ImageButton>(Resource.Id.files_pin)!; pin.Enabled=earlier?.Enabled!=false; pin.Click+=(_,_)=>ui.Run(()=>Choose(pinned==false)); Pin();
    }
    internal void Read()
    {
        if(pinned==null && pin.Enabled) ui.Run(()=>Choose(null));
    }
    internal void Expand()=>head.SetExpanded(true);
    // Saves the choice, or reads the saved one when there is none. Meanwhile the pin cannot be pressed, also when another account is opened. A page reads it until it knows it, once in a visit.
    private async Task Choose(bool? on)
    {
        pin.Enabled=false;
        try {
            if(on!=null) await Appearance.Save(new HostSettings(PinFilesHeader:on));
            pinned=on ?? await Appearance.Pinned(); Pin();
        } finally { pin.Enabled=true; }
    }
    /// <summary>Shows the saved choice. Pinned, the head stands still; unpinned, it leaves with the list and comes back on the way up.</summary>
    private void Pin()
    {
        head.SetExpanded(true,false);
        var content=head.GetChildAt(0)!; var scroll=(AppBarLayout.LayoutParams)content.LayoutParameters!;
        bool still=pinned!=false; scroll.ScrollFlags=still ? AppBarLayout.LayoutParams.ScrollFlagNoScroll : AppBarLayout.LayoutParams.ScrollFlagScroll | AppBarLayout.LayoutParams.ScrollFlagEnterAlways;
        content.LayoutParameters=scroll;
        pin.Activated=still; pin.ContentDescription=pin.TooltipText=ui.GetString(still ? Resource.String.files_unpin : Resource.String.files_pin);
    }
}
