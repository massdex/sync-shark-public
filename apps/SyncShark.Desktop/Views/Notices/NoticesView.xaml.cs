using System.Windows.Controls;
namespace Massdex.SyncShark.Desktop.Views.Notices;
/// <summary>Displays the visible or ignored notices of the chosen pairs, with the stopped drives and preserved saves above them.</summary>
public partial class NoticesView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public NoticesView()
    {
        InitializeComponent();
        Shared.DetailDismissal.Attach(this, Panel, () => ((ViewModels.Notices.NoticesViewModel)DataContext).Detail = null);
    }
}
