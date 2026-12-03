using System.ComponentModel;
using System.Windows;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>The Add pair dialog. It stays open while a create is outstanding.</summary>
public partial class AddPairWindow : Window
{
    private AddPairViewModel? _viewModel;
    private bool _allowClose;

    /// <summary>Creates the dialog.</summary>
    public AddPairWindow()
    {
        InitializeComponent();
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
            DialogResult = true;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose && _viewModel?.TryClose() == false) e.Cancel = true;
    }
}
