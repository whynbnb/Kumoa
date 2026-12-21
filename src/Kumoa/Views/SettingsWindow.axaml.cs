using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private AboutWindow? _aboutWindow;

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
        var loc = services.Localization;

        _viewModel.CloseRequested += (_, _) => Close();
        _viewModel.ConfirmDeleteAsync = async providerName =>
        {
            var dialog = new ConfirmWindow(
                loc.Get("ProviderDeleteConfirmTitle"),
                loc.Format("ProviderDeleteConfirmMessage", providerName),
                loc.Get("ProviderDelete"),
                loc.Get("Cancel"));
            return await dialog.ShowDialog<bool>(this);
        };

        _viewModel.PickConfigExportPath = suggested =>
            PickSaveFileAsync(loc.Get("ConfigExportPickerTitle"), suggested, "Kumoa config", "json");
        _viewModel.PickConfigImportPath = () => PickOpenConfigFileAsync(loc.Get("ConfigImportPickerTitle"));
        _viewModel.ConfirmConfigImportAsync = async (title, message) =>
        {
            var dialog = new ConfirmWindow(title, message, loc.Get("ConfigImportConfirmAction"), loc.Get("Cancel"));
            return await dialog.ShowDialog<bool>(this);
        };
        _viewModel.RequestConfigMasterPassword = async (isExport, initialError) =>
        {
            var dialog = new MasterPasswordWindow(loc, isExport, initialError);
            return await dialog.ShowDialog<bool>(this) ? dialog.Password : null;
        };

        _viewModel.AboutRequested += async (_, _) =>
        {
            if (_aboutWindow is not null)
            {
                _aboutWindow.Activate();
                return;
            }
            var window = new AboutWindow(services);
            _aboutWindow = window;
            try
            {
                await window.ShowDialog(this);
            }
            finally
            {
                _aboutWindow = null;
            }
        };

        Opened += (_, _) => _viewModel.SelectTabCommand.Execute(initialTab);
    }

    /// <summary>Switches the visible settings tab (used by the native application menu).</summary>
    public void SelectTab(string tab) => _viewModel?.SelectTabCommand.Execute(tab);

    private async Task<string?> PickSaveFileAsync(string title, string suggestedName, string typeName, string extension)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices =
            [
                new FilePickerFileType(typeName)
                {
                    Patterns = [$"*.{extension}"],
                },
            ],
        });
        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickOpenConfigFileAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Kumoa config")
                {
                    Patterns = ["*.json"],
                },
                FilePickerFileTypes.All,
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private void OnAnalysisPrefsLostFocus(object? sender, RoutedEventArgs e)
        => _viewModel.SaveAnalysisPreferences();
}
