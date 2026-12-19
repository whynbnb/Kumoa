using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Kumoa.Core.Models;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly MainViewModel _viewModel;
    private bool _settingsOpen;
    private bool _managerOpen;
    private bool _tagsOpen;

    // Parameterless constructor for the XAML designer.
    public MainWindow()
    {
        InitializeComponent();
        _services = null!;
        _viewModel = null!;
    }

    public MainWindow(AppServices services, MainViewModel viewModel)
    {
        InitializeComponent();
        _services = services;
        _viewModel = viewModel;
        DataContext = viewModel;

        viewModel.RequestOpenSettings = () => _ = OpenSettingsAsync("providers");
        viewModel.ConfirmDeleteAsync = ConfirmDeleteAsync;
        viewModel.RequestFolderName = PickFolderNameAsync;
        viewModel.RequestFolderMoveTarget = PickFolderMoveTargetAsync;
        viewModel.ConfirmFolderDeleteAsync = ConfirmDeleteFolderAsync;
        viewModel.RequestLinkMoveTarget = PickLinkMoveTargetAsync;
        viewModel.RequestTextInput = PickTextInputAsync;
        viewModel.PickExportPath = PickExportPathAsync;

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closing += (_, _) =>
        {
            if (_viewModel.IsAnalyzing)
                _viewModel.CancelAnalysisCommand.Execute(null);
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_viewModel is null || _services is null)
        {
            base.OnKeyDown(e);
            return;
        }

        var key = e.Key;
        var modifiers = e.KeyModifiers;
        var command = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        var shift = (modifiers & KeyModifiers.Shift) != 0;
        var isTextInput = FocusManager?.GetFocusedElement() is TextBox;

        if (command)
        {
            switch (key)
            {
                case Key.F:
                    FocusSearch();
                    e.Handled = true;
                    return;
                case Key.N when !shift:
                    _ = ShowLinkEditorAsync(null);
                    e.Handled = true;
                    return;
                case Key.I when !shift:
                    _ = PickAndImportAsync();
                    e.Handled = true;
                    return;
                case Key.E when !shift && _viewModel.SelectedLink is { } selected:
                    _ = ShowLinkEditorAsync(selected.Model);
                    e.Handled = true;
                    return;
                case Key.A when !isTextInput:
                    if (shift)
                        _viewModel.InvertSelectionCommand.Execute(null);
                    else
                        _viewModel.SelectAllVisibleCommand.Execute(null);
                    e.Handled = true;
                    return;
            }
        }
        else if (!isTextInput)
        {
            switch (key)
            {
                case Key.Delete:
                case Key.Back:
                    if (_viewModel.SelectedCount > 0)
                        _viewModel.DeleteCheckedCommand.Execute(null);
                    else
                        _viewModel.DeleteSelectedCommand.Execute(null);
                    e.Handled = true;
                    return;
                case Key.Enter:
                    _viewModel.OpenSelectedCommand.Execute(null);
                    e.Handled = true;
                    return;
                case Key.Escape:
                    _viewModel.ClearAllFiltersCommand.Execute(null);
                    e.Handled = true;
                    return;
                case Key.OemQuestion:
                case Key.Divide:
                    FocusSearch();
                    e.Handled = true;
                    return;
            }
        }

        base.OnKeyDown(e);
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e) => await PickAndImportAsync();

    private void OnExportMarkdownClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.ExportCurrentMarkdownCommand.Execute(null);
    }

    private void OnExportCsvClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.ExportCurrentCsvCommand.Execute(null);
    }

    private async Task<string?> PickExportPathAsync(string title, string suggestedName, string extension)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices =
            [
                new FilePickerFileType(extension.ToUpperInvariant())
                {
                    Patterns = [$"*.{extension}"],
                },
            ],
        });
        return file?.TryGetLocalPath();
    }

    private async Task PickAndImportAsync()
    {
        if (_services is null)
            return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _services.Localization.Get("ImportPickerTitle"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Bookmark exports")
                {
                    Patterns = ["*.html", "*.htm", "*.json", "*.csv"],
                },
                FilePickerFileTypes.All,
            ],
        });

        var paths = files
            .Select(file => file.TryGetLocalPath())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToList();
        if (paths.Count > 0)
            await _viewModel.ImportFilesAsync(paths);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
            return;

        var paths = new List<string>();
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                continue;
            var extension = Path.GetExtension(path);
            if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
                paths.Add(path);
        }

        if (paths.Count > 0)
            await _viewModel.ImportFilesAsync(paths);
        else
            _viewModel.ShowToast(_services.Localization.Get("ToastImportEmpty"), isError: true);
    }

    private async void OnAddClick(object? sender, RoutedEventArgs e) => await ShowLinkEditorAsync(null);

    /// <summary>Opens the "Add link" dialog (used by the --add-link command line shortcut).</summary>
    public Task ShowAddLinkDialogAsync() => ShowLinkEditorAsync(null);

    /// <summary>Opens the data manager dialog (used by the --manage command line shortcut).</summary>
    public Task ShowManagerDialogAsync() => OpenManagerAsync();

    private async void OnEditSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedLink is { } selected)
            await ShowLinkEditorAsync(selected.Model);
    }

    private async Task ShowLinkEditorAsync(LinkRecord? existing)
    {
        var editor = new LinkEditorWindow(_services, existing);
        var saved = await editor.ShowDialog<bool>(this);
        if (saved && editor.SavedLinkId is { } id)
        {
            await _viewModel.ShowLinkAsync(id);
            _viewModel.ShowToast(_services.Localization.Get(existing is null ? "ToastLinkSaved" : "ToastLinkUpdated"));
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e) => await OpenSettingsAsync("general");

    private async void OnManageClick(object? sender, RoutedEventArgs e) => await OpenManagerAsync();

    private async void OnManageTagsClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _tagsOpen)
            return;

        _tagsOpen = true;
        try
        {
            var window = new TagManagerWindow(_services);
            await window.ShowDialog(this);
        }
        finally
        {
            _tagsOpen = false;
        }

        await _viewModel.ReloadLinksAsync();
    }

    private async Task OpenManagerAsync()
    {
        if (_services is null || _managerOpen)
            return;

        _managerOpen = true;
        try
        {
            var window = new LibraryManagerWindow(_services);
            await window.ShowDialog(this);
        }
        finally
        {
            _managerOpen = false;
        }

        await _viewModel.ReloadLinksAsync();
    }

    private async Task OpenSettingsAsync(string tab)
    {
        if (_services is null || _settingsOpen)
            return;

        _settingsOpen = true;
        try
        {
            var window = new SettingsWindow(_services, tab);
            await window.ShowDialog(this);
        }
        finally
        {
            _settingsOpen = false;
        }
    }

    private async Task<bool> ConfirmDeleteAsync(int count)
    {
        var loc = _services.Localization;
        var dialog = new ConfirmWindow(
            loc.Get("ConfirmDeleteTitle"),
            loc.Format("ConfirmDeleteMessageFormat", count),
            loc.Get("Delete"),
            loc.Get("Cancel"));
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task<string?> PickFolderNameAsync(string? initialName, string? contextPath)
    {
        if (_services is null)
            return null;
        var dialog = new FolderNameWindow(_services, initialName, contextPath);
        return await dialog.ShowDialog<bool>(this) ? dialog.FolderName : null;
    }

    private async Task<string?> PickFolderMoveTargetAsync(string folderId, string folderName, string folderPath)
    {
        if (_services is null)
            return null;
        var folders = await _services.Repository.GetFoldersAsync();
        var dialog = new FolderMoveWindow(_services, folderId, folderPath, folders);
        return await dialog.ShowDialog<bool>(this) ? dialog.SelectedFolderId : null;
    }

    private async Task<string?> PickLinkMoveTargetAsync(int count)
    {
        if (_services is null)
            return null;
        var loc = _services.Localization;
        var folders = await _services.Repository.GetFoldersAsync();
        var dialog = new FolderPickerWindow(
            _services,
            loc.Get("BatchMoveTitle"),
            loc.Format("BatchMoveSubtitleFormat", count),
            loc.Get("BatchMoveAction"),
            loc.Get("BatchMoveRoot"),
            folders);
        return await dialog.ShowDialog<bool>(this) ? dialog.SelectedFolderId : null;
    }

    private async Task<string?> PickTextInputAsync(string title, string subtitle, string placeholder, string confirmText)
    {
        if (_services is null)
            return null;
        var dialog = new TextPromptWindow(_services.Localization, title, subtitle, placeholder, confirmText);
        return await dialog.ShowDialog<bool>(this) ? dialog.Value : null;
    }

    private async Task<bool> ConfirmDeleteFolderAsync(string title, string message)
    {
        var loc = _services.Localization;
        var dialog = new ConfirmWindow(title, message, loc.Get("Delete"), loc.Get("Cancel"));
        return await dialog.ShowDialog<bool>(this);
    }
}
