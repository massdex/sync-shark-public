using System.Windows.Controls;
namespace Massdex.SyncShark.Desktop.Views.Notices;
/// <summary>Displays visible or ignored notices for the selected pair.</summary>
public partial class NoticesView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public NoticesView()
    {
        InitializeComponent();
        Shared.DetailDismissal.Attach(this, Panel, () => ((ViewModels.Notices.NoticesViewModel)DataContext).Detail = null);
    }
}
