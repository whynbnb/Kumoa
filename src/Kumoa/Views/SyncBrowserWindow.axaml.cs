using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class SyncBrowserWindow : Window
{
    private readonly SyncBrowserViewModel? _viewModel;

    // Parameterless constructor for the XAML designer.
    public SyncBrowserWindow()
    {
        InitializeComponent();
    }

    public SyncBrowserWindow(AppServices services, string sourceId, string sourceName)
    {
        InitializeComponent();
        _viewModel = new SyncBrowserViewModel(services, sourceId, sourceName);
        DataContext = _viewModel;
        var loc = services.Localization;
        _viewModel.ConfirmAsync = async (title, message) =>
        {
            var dialog = new ConfirmWindow(title, message, loc.Get("ManagerConfirm"), loc.Get("Cancel"));
            return await dialog.ShowDialog<bool>(this);
        };
        Opened += async (_, _) => await _viewModel.ReloadAsync();
    }

    public bool LibraryChanged => _viewModel?.LibraryChanged ?? false;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
