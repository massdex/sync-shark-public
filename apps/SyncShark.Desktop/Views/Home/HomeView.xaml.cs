using System.Windows.Controls;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Massdex.SyncShark.Desktop.ViewModels.Home;
namespace Massdex.SyncShark.Desktop.Views.Home;
/// <summary>Displays the workspace overview and pair navigation.</summary>
public partial class HomeView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public HomeView() : this(null) {}
    internal HomeView(Action<string>? notify) {
        this.notify=notify ?? Notify;
        InitializeComponent();
        DataContextChanged+=(_,_)=>Listen(); IsVisibleChanged+=(_,_)=>Listen();
    }
    private readonly Action<string> notify;
    private HomeViewModel? listening;
    private void Listen() {
        var home=IsVisible ? DataContext as HomeViewModel : null;
        if(listening==home) return;
        if(listening!=null) listening.Announce-=notify;
        listening=home;
        if(home!=null) { home.Announce+=notify; home.UpdateActivity(); }
    }
    private void Notify(string message) {
        if(AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(LiveHeadline)?.RaiseNotificationEvent(AutomationNotificationKind.Other,AutomationNotificationProcessing.MostRecent,message,nameof(LiveHeadline));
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
