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
    private static void Fit(ListBox list)
    {
        // A visible row contains at least one line of text, even at the most compact density.
        if (list.DataContext is HomeViewModel home) home.PreviewCapacity=(int)Math.Ceiling(list.ActualHeight/list.FontSize);
    }
}
