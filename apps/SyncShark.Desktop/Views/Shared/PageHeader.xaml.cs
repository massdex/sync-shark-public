using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Views.Shared;

/// <summary>The workspace and tray share one title row and account scope.</summary>
public partial class PageHeader : UserControl
{
    public PageHeader() => InitializeComponent();
    private void Attach(object sender, RoutedEventArgs e)
    {
        var shell = Window.GetWindow(this)?.DataContext as ShellViewModel ?? System.Windows.Application.Current?.MainWindow?.DataContext as ShellViewModel;
        Account.DataContext = shell;
    }
    internal void ShowSearch(){if(SearchLabel==null)return;FilterPopup.IsOpen=true;SearchField.Focus();}
    public static readonly DependencyProperty SearchCommandProperty=DependencyProperty.Register(nameof(SearchCommand),typeof(System.Windows.Input.ICommand),typeof(PageHeader));
    public System.Windows.Input.ICommand? SearchCommand {get=>(System.Windows.Input.ICommand?)GetValue(SearchCommandProperty);set=>SetValue(SearchCommandProperty,value);}
    // Escape reaches here from the funnel or from inside the box; an open drop-down list takes its own Escape first.
    private void FilterKeys(object sender,System.Windows.Input.KeyEventArgs e){if(e.Key!=System.Windows.Input.Key.Escape||!FilterPopup.IsOpen)return;FilterPopup.IsOpen=false;Funnel.Focus();e.Handled=true;}
    private void SearchKeys(object sender,System.Windows.Input.KeyEventArgs e){if(SearchCommand!=null && e.Key==System.Windows.Input.Key.Enter){SearchCommand.Execute(null);FilterPopup.IsOpen=false;Funnel.Focus();e.Handled=true;}}
    private void OpenFilters(object sender, RoutedEventArgs e) => FilterPopup.IsOpen = true;
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(PageHeader));
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public static readonly DependencyProperty SearchLabelProperty = DependencyProperty.Register(nameof(SearchLabel), typeof(string), typeof(PageHeader));
    public string? SearchLabel { get => (string?)GetValue(SearchLabelProperty); set => SetValue(SearchLabelProperty, value); }
    public static readonly DependencyProperty FilterTemplateProperty = DependencyProperty.Register(nameof(FilterTemplate), typeof(DataTemplate), typeof(PageHeader));
    public DataTemplate? FilterTemplate { get => (DataTemplate?)GetValue(FilterTemplateProperty); set => SetValue(FilterTemplateProperty, value); }
    public static readonly DependencyProperty FilterActiveProperty = DependencyProperty.Register(nameof(FilterActive), typeof(bool), typeof(PageHeader));
    public bool FilterActive { get => (bool)GetValue(FilterActiveProperty); set => SetValue(FilterActiveProperty, value); }
    public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(nameof(StatusText), typeof(string), typeof(PageHeader));
    public string? StatusText { get => (string?)GetValue(StatusTextProperty); set => SetValue(StatusTextProperty, value); }
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(UIElement), typeof(PageHeader));
    public UIElement? Icon { get => (UIElement?)GetValue(IconProperty); set => SetValue(IconProperty,value); }
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(PageHeader));
    public string? Subtitle { get => (string?)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public static readonly DependencyProperty AfterFilterProperty = DependencyProperty.Register(nameof(AfterFilter), typeof(UIElement), typeof(PageHeader));
    public UIElement? AfterFilter { get => (UIElement?)GetValue(AfterFilterProperty); set => SetValue(AfterFilterProperty, value); }
    public static readonly DependencyProperty AfterAccountProperty = DependencyProperty.Register(nameof(AfterAccount), typeof(UIElement), typeof(PageHeader));
    public UIElement? AfterAccount { get => (UIElement?)GetValue(AfterAccountProperty); set => SetValue(AfterAccountProperty, value); }
    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(nameof(Actions), typeof(UIElement), typeof(PageHeader));
    public UIElement? Actions { get => (UIElement?)GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
}
