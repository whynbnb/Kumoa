using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class LibraryManagerWindow : Window
{
    private readonly LibraryManagerViewModel _viewModel;

    public LibraryManagerWindow()
    {
        InitializeComponent();
        _viewModel = null!;
    }

    public LibraryManagerWindow(AppServices services, string initialTab = "overview")
    {
        InitializeComponent();
        _viewModel = new LibraryManagerViewModel(services);
        DataContext = _viewModel;
        var loc = services.Localization;

        _viewModel.PickBackupExportPath = suggested =>
            PickSaveFileAsync(loc.Get("ExportBackupPickerTitle"), suggested, "Kumoa backup", "json");
        _viewModel.PickHtmlExportPath = suggested =>
            PickSaveFileAsync(loc.Get("ExportHtmlPickerTitle"), suggested, "HTML", "html");
        _viewModel.PickBackupImportPath = () =>
            PickOpenBackupAsync(loc.Get("ImportBackupPickerTitle"));
        _viewModel.ConfirmAsync = async (title, message) =>
        {
            var dialog = new ConfirmWindow(title, message, loc.Get("ManagerConfirm"), loc.Get("Cancel"));
            return await dialog.ShowDialog<bool>(this);
        };
        _viewModel.OpenDeepCleanHandler = async scope =>
        {
            var dialog = new LinkCleanupWindow(services, initialScope: scope);
            await dialog.ShowDialog(this);
            return dialog.AppliedAny;
        };
        _viewModel.AddSyncSourceHandler = async () =>
        {
            var dialog = new SyncSourceEditorWindow(services, existing: null);
            return await dialog.ShowDialog<bool>(this);
        };
        _viewModel.EditSyncSourceHandler = async sourceId =>
        {
            var source = await services.Repository.GetSyncSourceAsync(sourceId);
            if (source is null)
                return false;
            var dialog = new SyncSourceEditorWindow(services, source);
            return await dialog.ShowDialog<bool>(this);
        };
        _viewModel.OpenSyncBrowserHandler = async sourceId =>
        {
            var source = await services.Repository.GetSyncSourceAsync(sourceId);
            if (source is null)
                return false;
            var dialog = new SyncBrowserWindow(services, source.Id, source.Name);
            await dialog.ShowDialog(this);
            return dialog.LibraryChanged;
        };
        _viewModel.PickFolderSyncPathHandler = async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = loc.Get("FolderSyncPickerTitle"),
                AllowMultiple = false,
            });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        };

        Opened += async (_, _) =>
        {
            await _viewModel.InitializeAsync();
            if (!string.IsNullOrWhiteSpace(initialTab) && initialTab != "overview")
                await _viewModel.OpenTabAsync(initialTab);
        };
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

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

    private async Task<string?> PickOpenBackupAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Kumoa backup")
                {
                    Patterns = ["*.json"],
                },
                FilePickerFileTypes.All,
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
