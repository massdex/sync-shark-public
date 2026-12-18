using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Views.Shared;

/// <summary>The workspace and folder trees share the same filter popup and keyboard behavior.</summary>
public partial class FolderFilter : UserControl
{
    /// <summary>Loads the filter and its popup.</summary>
    public FolderFilter() => InitializeComponent();
    internal void ShowSearch(){if(SearchLabel==null)return;FilterPopup.IsOpen=true;SearchField.Focus();}
    /// <summary>Identifies the corresponding filter binding.</summary>
    public static readonly DependencyProperty SearchCommandProperty=DependencyProperty.Register(nameof(SearchCommand),typeof(System.Windows.Input.ICommand),typeof(FolderFilter));
    /// <summary>Submits the current search on Enter.</summary>
    public System.Windows.Input.ICommand? SearchCommand {get=>(System.Windows.Input.ICommand?)GetValue(SearchCommandProperty);set=>SetValue(SearchCommandProperty,value);}
    // Escape reaches here from the funnel or from inside the box; an open drop-down list takes its own Escape first.
    private void FilterKeys(object sender,System.Windows.Input.KeyEventArgs e){if(e.Key!=System.Windows.Input.Key.Escape||!FilterPopup.IsOpen)return;FilterPopup.IsOpen=false;Funnel.Focus();e.Handled=true;}
    private void SearchKeys(object sender,System.Windows.Input.KeyEventArgs e){if(SearchCommand!=null && e.Key==System.Windows.Input.Key.Enter){SearchCommand.Execute(null);FilterPopup.IsOpen=false;Funnel.Focus();e.Handled=true;}}
    private void OpenFilters(object sender, RoutedEventArgs e) => FilterPopup.IsOpen = true;
    /// <summary>Identifies the corresponding filter binding.</summary>
    public static readonly DependencyProperty SearchLabelProperty = DependencyProperty.Register(nameof(SearchLabel), typeof(string), typeof(FolderFilter));
    /// <summary>Caption for the search field.</summary>
    public string? SearchLabel { get => (string?)GetValue(SearchLabelProperty); set => SetValue(SearchLabelProperty, value); }
    /// <summary>Identifies the corresponding filter binding.</summary>
    public static readonly DependencyProperty FilterTemplateProperty = DependencyProperty.Register(nameof(FilterTemplate), typeof(DataTemplate), typeof(FolderFilter));
    /// <summary>Additional choices shown below search.</summary>
    public DataTemplate? FilterTemplate { get => (DataTemplate?)GetValue(FilterTemplateProperty); set => SetValue(FilterTemplateProperty, value); }
    /// <summary>Identifies the corresponding filter binding.</summary>
    public static readonly DependencyProperty FilterActiveProperty = DependencyProperty.Register(nameof(FilterActive), typeof(bool), typeof(FolderFilter));
    /// <summary>Indicates whether any filter is active.</summary>
    public bool FilterActive { get => (bool)GetValue(FilterActiveProperty); set => SetValue(FilterActiveProperty, value); }
}
