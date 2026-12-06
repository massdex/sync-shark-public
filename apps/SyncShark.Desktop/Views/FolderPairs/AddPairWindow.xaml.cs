using System.ComponentModel;
using System.Windows;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>The Add pair dialog. It stays open while a create is outstanding.</summary>
public sealed class AddPairWindow : Window
{
    private AddPairViewModel? _viewModel;
    private bool _allowClose;

    /// <summary>Creates the dialog.</summary>
    public AddPairWindow()
    {
        Content = new AddPairForm();
        Width=540; SizeToContent=SizeToContent.Height; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Title=Massdex.SyncShark.Desktop.Text.DesktopText.Get("AddPair");
        DataContextChanged += OnDataContextChanged;
        Closing += OnClosing;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
        }

        _viewModel = e.NewValue as AddPairViewModel;
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested += OnCloseRequested;
        }
    }

    private void OnCloseRequested()
    {
        _allowClose = true;
        if (IsLoaded)
        {
            DialogResult = _viewModel?.Created == true;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose && _viewModel?.TryClose() == false) e.Cancel = true;
    }
}

/// <summary>The same pair draft fields are used inline and by existing window callers.</summary>
public partial class AddPairForm : System.Windows.Controls.UserControl
{
    public AddPairForm() => InitializeComponent();
}
