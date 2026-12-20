using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Models;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class SyncSourceEditorWindow : Window
{
    private readonly SyncSourceEditorViewModel? _viewModel;

    // Parameterless constructor for the XAML designer.
    public SyncSourceEditorWindow()
    {
        InitializeComponent();
    }

    public SyncSourceEditorWindow(AppServices services, SyncSourceRecord? existing)
    {
        InitializeComponent();
        _viewModel = new SyncSourceEditorViewModel(services, existing);
        DataContext = _viewModel;
    }

    public string? SavedSourceId => _viewModel?.SavedSourceId;

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        if (await _viewModel.SaveAsync())
            Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
