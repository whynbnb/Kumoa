using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    // Parameterless constructor for the XAML designer.
    public SettingsWindow()
    {
        InitializeComponent();
        _viewModel = null!;
    }

    public SettingsWindow(AppServices services, string initialTab)
    {
        InitializeComponent();
        _viewModel = new SettingsViewModel(services);
        DataContext = _viewModel;

        _viewModel.CloseRequested += (_, _) => Close();
        _viewModel.ConfirmDeleteAsync = async providerName =>
        {
            var loc = services.Localization;
            var dialog = new ConfirmWindow(
                loc.Get("ProviderDeleteConfirmTitle"),
                loc.Format("ProviderDeleteConfirmMessage", providerName),
                loc.Get("ProviderDelete"),
                loc.Get("Cancel"));
            return await dialog.ShowDialog<bool>(this);
        };

        Opened += (_, _) => _viewModel.SelectTabCommand.Execute(initialTab);
    }

    private void OnAnalysisPrefsLostFocus(object? sender, RoutedEventArgs e)
        => _viewModel.SaveAnalysisPreferences();
}
