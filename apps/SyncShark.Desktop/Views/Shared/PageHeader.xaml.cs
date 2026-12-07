using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        Density.DataContext = shell?.Settings;
    }
    private void OpenFilters(object sender, RoutedEventArgs e) => FilterPopup.IsOpen = true;
    private void OpenSearch(object sender, RoutedEventArgs e) => Dispatcher.InvokeAsync(() => SearchField.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    private void CloseSearch(object sender, RoutedEventArgs e) => SearchField.Clear();
    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        SearchToggle.IsChecked = false;
        SearchToggle.Focus();
        e.Handled = true;
    }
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
    public static readonly DependencyProperty RetryCommandProperty = DependencyProperty.Register(nameof(RetryCommand), typeof(ICommand), typeof(PageHeader));
    public ICommand? RetryCommand { get => (ICommand?)GetValue(RetryCommandProperty); set => SetValue(RetryCommandProperty, value); }
    public static readonly DependencyProperty ShowDensityProperty = DependencyProperty.Register(nameof(ShowDensity), typeof(bool), typeof(PageHeader));
    public bool ShowDensity { get => (bool)GetValue(ShowDensityProperty); set => SetValue(ShowDensityProperty, value); }
    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(nameof(Actions), typeof(UIElement), typeof(PageHeader));
    public UIElement? Actions { get => (UIElement?)GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
}
