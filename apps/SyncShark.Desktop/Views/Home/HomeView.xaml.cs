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
        InitializeComponent(); DataContextChanged+=(_,e)=>{
            if(e.OldValue is HomeViewModel old) old.PropertyChanged-=Announce;
            if(e.NewValue is HomeViewModel current) current.PropertyChanged+=Announce;
        };
    }
    private void Announce(object? sender,System.ComponentModel.PropertyChangedEventArgs e) {
        if(sender is HomeViewModel home && IsVisible && e.PropertyName==nameof(HomeViewModel.Announcement) && AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(LiveHeadline)?.RaiseNotificationEvent(AutomationNotificationKind.Other,AutomationNotificationProcessing.MostRecent,home.Announcement,nameof(LiveHeadline));
    }
    private void MeasurePreview(object sender, SizeChangedEventArgs e) => Fit((ListBox)sender);
    private void PreviewChanged(object sender, DependencyPropertyChangedEventArgs e) => Fit((ListBox)sender);
    private static void Fit(ListBox list)
    {
        if (list.ActualHeight <= 0 || list.DataContext is not HomeViewModel home) return;
        var height = (double)list.FindResource("RoomyActivityRowHeight");
        home.PreviewCapacity = (int)Math.Ceiling(list.ActualHeight / height);
    }
}
