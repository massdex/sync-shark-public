using System.Windows.Controls;
using System.Windows;
using Massdex.SyncShark.Desktop.ViewModels.Home;
namespace Massdex.SyncShark.Desktop.Views.Home;
/// <summary>Displays the workspace overview and pair navigation.</summary>
public partial class HomeView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public HomeView() => InitializeComponent();
    private void MeasurePreview(object sender, SizeChangedEventArgs e) => Fit((ListBox)sender);
    private void PreviewChanged(object sender, DependencyPropertyChangedEventArgs e) => Fit((ListBox)sender);
    private void PreviewRowChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && RecentList.ItemContainerGenerator.IndexFromContainer((ListBoxItem)sender) == 0) Fit(RecentList);
    }
    private static void Fit(ListBox list)
    {
        if (list.DataContext is not HomeViewModel home) return;
        var height = list.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { ActualHeight: > 0 } row
            ? row.ActualHeight : (double)list.FindResource("RoomyActivityRowHeight");
        home.PreviewCapacity = (int)Math.Ceiling(list.ActualHeight / height);
    }
}
