using System.Windows.Controls;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Massdex.SyncShark.Desktop.ViewModels.Home;
namespace Massdex.SyncShark.Desktop.Views.Home;
/// <summary>Displays the workspace overview and pair navigation.</summary>
public partial class HomeView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public HomeView() {
        InitializeComponent(); RecentList.ItemContainerGenerator.StatusChanged += ObserveFirstRow; DataContextChanged+=(_,e)=>{
            if(e.OldValue is HomeViewModel old) old.PropertyChanged-=Announce;
            if(e.NewValue is HomeViewModel current) current.PropertyChanged+=Announce;
        };
    }
    private void Announce(object? sender,System.ComponentModel.PropertyChangedEventArgs e) {
        if(IsVisible && e.PropertyName==nameof(HomeViewModel.Announcement) && AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(LiveHeadline)?.RaiseNotificationEvent(AutomationNotificationKind.Other,AutomationNotificationProcessing.MostRecent,LiveHeadline.Text,nameof(LiveHeadline));
    }
    private void MeasurePreview(object sender, SizeChangedEventArgs e) => Fit((ListBox)sender);
    private void PreviewChanged(object sender, DependencyPropertyChangedEventArgs e) => Fit((ListBox)sender);
    private ListBoxItem? measured;
    private void ObserveFirstRow(object? sender, EventArgs e)
    {
        var first=RecentList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
        if(ReferenceEquals(first,measured)) return;
        if(measured!=null) measured.SizeChanged-=PreviewRowChanged;
        measured=first; if(first!=null) first.SizeChanged+=PreviewRowChanged;
    }
    private void PreviewRowChanged(object sender, SizeChangedEventArgs e) { if(e.HeightChanged) Fit(RecentList); }
    private static void Fit(ListBox list)
    {
        if (list.DataContext is not HomeViewModel home) return;
        var height = list.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { ActualHeight: > 0 } row
            ? row.ActualHeight : (double)list.FindResource("RoomyActivityRowHeight");
        home.PreviewCapacity = (int)Math.Ceiling(list.ActualHeight / height);
    }
}
