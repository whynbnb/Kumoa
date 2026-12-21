using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kumoa.Core.Models;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly MainViewModel _viewModel;
    private bool _settingsOpen;
    private SettingsWindow? _settingsWindow;
    private bool _aboutOpen;
    private bool _managerOpen;
    private bool _tagsOpen;
    private const string LinkDragPrefix = "kumoa-link:";
    private PointerPressedEventArgs? _linkDragStart;
    private string? _linkDragId;
    private Point _linkDragStartPoint;
    private string? _scrollAnchorId;
    private double _scrollAnchorTop;
    private int _scrollAnchorGeneration;
    private CancellationTokenSource? _autoSyncCts;
    private const double CustomTitleBarHeight = 44;
    private static readonly bool IsMacOS = OperatingSystem.IsMacOS();
    private static readonly bool IsWindows = OperatingSystem.IsWindows();
    private bool? _appliedCustomChrome;
    private const uint Win32SystemMenuStyle = 0x00080000;

    private static (uint Style, uint ExStyle) EnsureWindowsSystemMenuStyle(uint style, uint exStyle)
        => (style | Win32SystemMenuStyle, exStyle);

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
        viewModel.RequestVirtualFolderMoveTarget = PickVirtualFolderMoveTargetAsync;
        viewModel.RequestAddToVirtualFolder = PickAddToVirtualFolderAsync;
        viewModel.ConfirmFolderDeleteAsync = ConfirmDeleteFolderAsync;
        viewModel.ConfirmConvertFolderAsync = ConfirmConvertFolderAsync;
        viewModel.RequestLinkMoveTarget = PickLinkMoveTargetAsync;
        viewModel.RequestTextInput = PickTextInputAsync;
        viewModel.ConfirmLinkCleanupAsync = async change =>
        {
            var dialog = new LinkCleanupConfirmWindow(services, change);
            return await dialog.ShowDialog<bool>(this);
        };
        viewModel.RequestOpenCleanupPanel = async linkId =>
        {
            var dialog = new LinkCleanupWindow(services, linkId);
            await dialog.ShowDialog(this);
            return dialog.AppliedAny;
        };
        viewModel.PickExportPath = PickExportPathAsync;
        viewModel.RequestOpenReader = record => _ = ShowReaderAsync(record);
        viewModel.ListResetRequested += ScrollLinkListToTop;
        viewModel.ListRebuildStarting += CaptureLinkListAnchor;
        viewModel.ListRebuildCompleted += RestoreLinkListAnchor;
        viewModel.LinkNavigationRequested += ScrollToLink;

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _services.SettingsChanged += OnSettingsChanged;
        if (IsWindows)
            Win32Properties.AddWindowStylesCallback(this, EnsureWindowsSystemMenuStyle);
        ApplyWindowChrome(force: true);
        Opened += (_, _) => StartAutoSyncLoop();
        Closing += (_, _) =>
        {
            _autoSyncCts?.Cancel();
            if (_viewModel.IsAnalyzing)
                _viewModel.CancelAnalysisCommand.Execute(null);
        };
        Closed += (_, _) =>
        {
            _services.SettingsChanged -= OnSettingsChanged;
            if (IsWindows)
                Win32Properties.RemoveWindowStylesCallback(this, EnsureWindowsSystemMenuStyle);
        };
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ApplyWindowChrome();
        else
            Dispatcher.UIThread.Post(() => ApplyWindowChrome());
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
            UpdateTitleBarLayout();
    }

    /// <summary>
    /// Applies either the integrated header title bar or the system title bar. On macOS the
    /// extended client area keeps native traffic lights on the left; on Windows/Linux the
    /// header draws caption buttons on the right and uses Avalonia's chrome hit-test roles
    /// (TitleBar/User/MinimizeButton/MaximizeButton/CloseButton) for native drag, double-click
    /// maximize and Windows 11 Snap layouts.
    /// </summary>
    private void ApplyWindowChrome(bool force = false)
    {
        if (_services is null)
            return;
        var custom = !_services.Settings.UseNativeTitleBar;
        if (force || _appliedCustomChrome != custom)
        {
            _appliedCustomChrome = custom;
            if (custom)
            {
                if (IsMacOS)
                {
                    ExtendClientAreaTitleBarHeightHint = CustomTitleBarHeight;
                    ExtendClientAreaToDecorationsHint = true;
                    WindowDecorations = WindowDecorations.Full;
                }
                else
                {
                    WindowDecorations = WindowDecorations.BorderOnly;
                    ExtendClientAreaTitleBarHeightHint = CustomTitleBarHeight;
                    ExtendClientAreaToDecorationsHint = true;
                }
            }
            else
            {
                ExtendClientAreaToDecorationsHint = false;
                ExtendClientAreaTitleBarHeightHint = -1;
                WindowDecorations = WindowDecorations.Full;
            }
        }
        UpdateTitleBarLayout();
    }

    private void UpdateTitleBarLayout()
    {
        if (TitleBarRoot is null)
            return;
        var custom = _appliedCustomChrome == true;
        var fullscreen = WindowState == WindowState.FullScreen;
        if (TrafficLightSpacer is not null)
        {
            var showTrafficLights = custom && IsMacOS;
            TrafficLightSpacer.IsVisible = showTrafficLights;
            TrafficLightSpacer.Width = showTrafficLights ? (fullscreen ? 12 : 72) : 0;
        }
        if (WindowControls is not null)
            WindowControls.IsVisible = custom && !IsMacOS;
        UpdateWindowStateGlyphs();
    }

    private void UpdateWindowStateGlyphs()
    {
        if (MaximizeGlyph is null || RestoreGlyph is null || MaximizeWindowButton is null)
            return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.IsVisible = !maximized;
        RestoreGlyph.IsVisible = maximized;
        if (_services is not null)
        {
            ToolTip.SetTip(MaximizeWindowButton, _services.Localization.Get(
                maximized ? "WindowRestoreTooltip" : "WindowMaximizeTooltip"));
        }
    }

    private void OnMinimizeWindowClick(object? sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void OnMaximizeWindowClick(object? sender, RoutedEventArgs e)
    {
        if (!CanResize)
            return;
        WindowState = WindowState is WindowState.Maximized or WindowState.FullScreen
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseWindowClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Linux uses Avalonia's move drag instead of OS-level title bar hit testing.</summary>
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_services is null || _appliedCustomChrome != true || IsMacOS || IsWindows)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<Button>().Any())
            return;
        if (e.ClickCount == 2)
        {
            if (CanResize)
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return;
        }
        if (e.ClickCount == 1)
        {
            BeginMoveDrag(e);
            e.Handled = true;
        }
    }

    private void StartAutoSyncLoop()
    {
        if (_services is null)
            return;
        _autoSyncCts?.Cancel();
        var cts = new CancellationTokenSource();
        _autoSyncCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        var results = await _services.Sync.SyncDueSourcesAsync(_services.Settings.GitHubToken, cts.Token);
                        var newCount = results.Sum(r => r.NewCount);
                        if (results.Count > 0 && newCount > 0)
                        {
                            var sourceCount = results.Count;
                            Dispatcher.UIThread.Post(() =>
                                _viewModel?.ShowToast(_services.Localization.Format(
                                    "ToastAutoSyncDoneFormat", sourceCount, newCount)));
                        }
                    }
                    catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch
                    {
                        // Automatic sync is best effort; failures are stored on each source.
                    }
                    await Task.Delay(TimeSpan.FromMinutes(5), cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // The window closed while the auto-sync loop was waiting.
            }
        });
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

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null)
            return;
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsXButton1Pressed)
        {
            if (_viewModel.CanGoBack)
                _viewModel.NavigateBackCommand.Execute(null);
            e.Handled = true;
        }
        else if (properties.IsXButton2Pressed)
        {
            if (_viewModel.CanGoForward)
                _viewModel.NavigateForwardCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void ScrollLinkListToTop()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (LinkList.ItemCount > 0)
                LinkList.ScrollIntoView(0);
            var scrollViewer = FindLinkListScrollViewer();
            if (scrollViewer is not null)
                scrollViewer.Offset = new Vector(scrollViewer.Offset.X, 0);
        }, DispatcherPriority.ContextIdle);
    }

    private ScrollViewer? FindLinkListScrollViewer()
        => LinkList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void ScrollToLink(string linkId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel is null)
                return;
            var index = -1;
            for (var i = 0; i < _viewModel.Links.Count; i++)
            {
                if (string.Equals(_viewModel.Links[i].Id, linkId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }
            if (index >= 0)
                LinkList.ScrollIntoView(index);
        }, DispatcherPriority.ContextIdle);
    }

    /// <summary>Remembers the top visible link row and its pixel offset before the list updates in place.</summary>
    private void CaptureLinkListAnchor()
    {
        _scrollAnchorId = null;
        _scrollAnchorGeneration++;
        var anchor = FindTopVisibleLinkContainer();
        if (anchor is null)
            return;
        _scrollAnchorId = anchor.Value.Id;
        _scrollAnchorTop = anchor.Value.Top;
    }

    /// <summary>Restores the remembered top row after layout so analysis/archive updates do not move the viewport.</summary>
    private void RestoreLinkListAnchor()
    {
        var anchorId = _scrollAnchorId;
        var anchorTop = _scrollAnchorTop;
        var generation = _scrollAnchorGeneration;
        _scrollAnchorId = null;
        if (anchorId is null)
            return;
        RestoreLinkListAnchorStep(anchorId, anchorTop, generation, attempt: 0);
    }

    private void RestoreLinkListAnchorStep(string anchorId, double anchorTop, int generation, int attempt)
    {
        // ContextIdle runs after layout/render, so container positions and scroll extent are up to date.
        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel is null)
                return;
            // Several analysis completions can update the list before the layout pass runs. Only the
            // newest capture may adjust the offset; older queued restores would fight over stale positions.
            if (generation != _scrollAnchorGeneration)
                return;
            var scrollViewer = FindLinkListScrollViewer();
            if (scrollViewer is null)
                return;

            var target = LinkList.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .FirstOrDefault(c => c.DataContext is LinkItemViewModel item &&
                                     string.Equals(item.Id, anchorId, StringComparison.Ordinal));
            if (target is null)
            {
                // If heavy height changes pushed the anchor outside the realized range, bring it back
                // by index and measure it again on the next idle pass.
                if (attempt >= 2)
                    return;
                var index = FindLinkIndex(anchorId);
                if (index < 0)
                    return;
                LinkList.ScrollIntoView(index);
                RestoreLinkListAnchorStep(anchorId, anchorTop, generation, attempt + 1);
                return;
            }

            var newTop = target.TranslatePoint(new Point(0, 0), LinkList)?.Y;
            if (newTop is null)
                return;
            var delta = newTop.Value - anchorTop;
            if (Math.Abs(delta) < 0.5)
                return;
            var maxOffset = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
            var newOffset = Math.Clamp(scrollViewer.Offset.Y + delta, 0, maxOffset);
            if (Math.Abs(newOffset - scrollViewer.Offset.Y) > 0.5)
                scrollViewer.Offset = new Vector(scrollViewer.Offset.X, newOffset);
        }, DispatcherPriority.ContextIdle);
    }

    private int FindLinkIndex(string linkId)
    {
        if (_viewModel is null)
            return -1;
        for (var i = 0; i < _viewModel.Links.Count; i++)
        {
            if (string.Equals(_viewModel.Links[i].Id, linkId, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private (string Id, double Top)? FindTopVisibleLinkContainer()
    {
        string? bestId = null;
        var bestTop = double.PositiveInfinity;
        foreach (var container in LinkList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (container.DataContext is not LinkItemViewModel item)
                continue;
            var top = container.TranslatePoint(new Point(0, 0), LinkList)?.Y;
            if (top is null)
                continue;
            var bottom = top.Value + container.Bounds.Height;
            if (bottom <= 0.5)
                continue;
            if (top.Value < bestTop)
            {
                bestTop = top.Value;
                bestId = item.Id;
            }
        }
        return bestId is null ? null : (bestId, bestTop);
    }

    // ---------------------------------------------------------------------
    // Drag & drop: reorder links in manual sort mode, or move them onto sidebar folders
    // ---------------------------------------------------------------------

    private void OnLinkListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null)
            return;
        var point = e.GetCurrentPoint(LinkList);
        if (!point.Properties.IsLeftButtonPressed)
            return;

        // Buttons inside a card (star, checkbox) keep their normal click behaviour.
        var sourceVisual = e.Source as Visual;
        if (FindVisualAncestor<Button>(sourceVisual) is not null ||
            FindVisualAncestor<ToggleButton>(sourceVisual) is not null ||
            FindVisualAncestor<CheckBox>(sourceVisual) is not null)
        {
            return;
        }

        var item = FindItemDataContext(sourceVisual);
        if (item is null)
            return;

        _linkDragStart = e;
        _linkDragId = item.Id;
        _linkDragStartPoint = point.Position;
    }

    private async void OnLinkListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_linkDragStart is null || _linkDragId is null)
            return;

        var point = e.GetCurrentPoint(LinkList);
        if (!point.Properties.IsLeftButtonPressed)
        {
            _linkDragStart = null;
            _linkDragId = null;
            return;
        }

        var delta = point.Position - _linkDragStartPoint;
        if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6)
            return;

        var pressedArgs = _linkDragStart;
        var linkId = _linkDragId;
        _linkDragStart = null;
        _linkDragId = null;

        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.CreateText(LinkDragPrefix + linkId));
        await DragDrop.DoDragDropAsync(pressedArgs, transfer, DragDropEffects.Move);
    }

    private void OnLinkListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _linkDragStart = null;
        _linkDragId = null;
    }

    private static string? GetDraggedLinkId(IDataTransfer data)
    {
        if (data is null || !data.Contains(DataFormat.Text))
            return null;
        var text = data.TryGetText();
        return text is not null && text.StartsWith(LinkDragPrefix, StringComparison.Ordinal)
            ? text[LinkDragPrefix.Length..]
            : null;
    }

    private void OnLinkCardDragOver(object? sender, DragEventArgs e)
    {
        var draggedId = GetDraggedLinkId(e.DataTransfer);
        if (draggedId is null || _viewModel is null)
            return;

        e.Handled = true;
        if (!_viewModel.IsManualSort ||
            sender is not Control { DataContext: LinkItemViewModel target } ||
            string.Equals(draggedId, target.Id, StringComparison.Ordinal))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = DragDropEffects.Move;
    }

    private async void OnLinkCardDrop(object? sender, DragEventArgs e)
    {
        var draggedId = GetDraggedLinkId(e.DataTransfer);
        if (draggedId is null || _viewModel is null)
            return;

        e.Handled = true;
        if (!_viewModel.IsManualSort ||
            sender is not Control { DataContext: LinkItemViewModel target } ||
            string.Equals(draggedId, target.Id, StringComparison.Ordinal))
            return;
        e.DragEffects = DragDropEffects.Move;
        await _viewModel.ReorderVisibleAsync(draggedId, target.Id);
    }

    private void OnFolderDragOver(object? sender, DragEventArgs e)
    {
        if (GetDraggedLinkId(e.DataTransfer) is null)
            return;
        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    private async void OnFolderDrop(object? sender, DragEventArgs e)
    {
        var draggedId = GetDraggedLinkId(e.DataTransfer);
        if (draggedId is null || _viewModel is null)
            return;

        e.Handled = true;
        if (sender is not Control { DataContext: FolderOptionViewModel folder })
            return;
        e.DragEffects = DragDropEffects.Move;

        var checkedIds = _viewModel.GetCheckedIds();
        var ids = checkedIds.Contains(draggedId) ? checkedIds : [draggedId];
        await _viewModel.MoveLinksToFolderAsync(ids, folder.Key);
    }

    private void OnVirtualFolderDragOver(object? sender, DragEventArgs e)
    {
        if (GetDraggedLinkId(e.DataTransfer) is null)
            return;
        e.DragEffects = DragDropEffects.Link;
        e.Handled = true;
    }

    private async void OnVirtualFolderDrop(object? sender, DragEventArgs e)
    {
        var draggedId = GetDraggedLinkId(e.DataTransfer);
        if (draggedId is null || _viewModel is null)
            return;

        e.Handled = true;
        if (sender is not Control { DataContext: VirtualFolderOptionViewModel folder })
            return;
        e.DragEffects = DragDropEffects.Link;

        var checkedIds = _viewModel.GetCheckedIds();
        var ids = checkedIds.Contains(draggedId) ? checkedIds : [draggedId];
        await _viewModel.AddLinksToVirtualFolderAsync(ids, folder.Key);
    }

    // ---------------------------------------------------------------------
    // Sidebar folder hover quick-move & context menus
    // ---------------------------------------------------------------------

    private void OnFolderRowPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: FolderOptionViewModel folder })
            folder.IsHovered = true;
    }

    private void OnFolderRowPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: FolderOptionViewModel folder })
            folder.IsHovered = false;
    }

    private async void OnFolderMoveSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not MenuItem { DataContext: FolderOptionViewModel folder })
            return;
        await _viewModel.QuickMoveToFolderAsync(folder.Key);
    }

    private void OnVirtualFolderRowPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: VirtualFolderOptionViewModel folder })
            folder.IsHovered = true;
    }

    private void OnVirtualFolderRowPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: VirtualFolderOptionViewModel folder })
            folder.IsHovered = false;
    }

    private async void OnVirtualFolderAddSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not MenuItem { DataContext: VirtualFolderOptionViewModel folder })
            return;
        await _viewModel.QuickAddToVirtualFolderAsync(folder.Key);
    }

    private async void OnConvertTagClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not MenuItem { DataContext: FilterOptionViewModel tag })
            return;
        await _viewModel.ConvertTagToVirtualFolderAsync(tag.Key);
    }

    private void OnLinkCardContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_viewModel is null)
            return;
        if (sender is Control { DataContext: LinkItemViewModel item })
            _viewModel.SelectedLink = item;
    }

    private void OnLinkMenuItemClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not MenuItem { Tag: string action })
            return;
        switch (action)
        {
            case "open":
                _viewModel.OpenSelectedCommand.Execute(null);
                break;
            case "edit":
                if (_viewModel.SelectedLink is { } selected)
                    _ = ShowLinkEditorAsync(selected.Model);
                break;
            case "analyze":
                _viewModel.AnalyzeSelectedOneCommand.Execute(null);
                break;
            case "favorite":
                _viewModel.ToggleFavoriteSelectedCommand.Execute(null);
                break;
            case "archive":
                _viewModel.ToggleArchiveSelectedCommand.Execute(null);
                break;
            case "move":
                _viewModel.MoveSelectedCommand.Execute(null);
                break;
            case "add-virtual":
                _viewModel.AddSelectedToVirtualFolderCommand.Execute(null);
                break;
            case "add-tags":
                _viewModel.AddTagsSelectedCommand.Execute(null);
                break;
            case "remove-tags":
                _viewModel.RemoveTagsSelectedCommand.Execute(null);
                break;
            case "check":
                _viewModel.CheckSelectedLinkCommand.Execute(null);
                break;
            case "snapshot":
                _viewModel.CapturePageSnapshotCommand.Execute(null);
                break;
            case "quick-clean":
                _viewModel.CleanSelectedCommand.Execute(null);
                break;
            case "deep-clean":
                _viewModel.DeepCleanSelectedCommand.Execute(null);
                break;
            case "copy":
                _viewModel.CopySelectedUrlCommand.Execute(null);
                break;
            case "delete":
                _viewModel.DeleteSelectedCommand.Execute(null);
                break;
        }
    }

    private static T? FindVisualAncestor<T>(Visual? source) where T : Visual
    {
        for (var current = source; current is not null; current = current.GetVisualParent())
        {
            if (current is T match)
                return match;
        }
        return null;
    }

    private static LinkItemViewModel? FindItemDataContext(Visual? source)
    {
        for (var current = source; current is not null; current = current.GetVisualParent())
        {
            if (current is ListBox)
                return null;
            if (current is Control { DataContext: LinkItemViewModel item })
                return item;
        }
        return null;
    }

    private async Task ShowReaderAsync(PageSnapshotRecord record)
    {
        if (_services is null)
            return;
        var window = new ReaderWindow(_services, record);
        await window.ShowDialog(this);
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
    public Task ShowManagerDialogAsync(string initialTab = "overview") => OpenManagerAsync(initialTab);

    private async void OnSyncClick(object? sender, RoutedEventArgs e) => await OpenManagerAsync("sync");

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
            if (existing is not null || _services.Settings.FocusImportedLink)
                await _viewModel.ShowLinkAsync(id);
            else
                await _viewModel.ReloadLinksAsync();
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

    private async Task OpenManagerAsync(string initialTab = "overview")
    {
        if (_services is null || _managerOpen)
            return;

        _managerOpen = true;
        try
        {
            var window = new LibraryManagerWindow(_services, initialTab);
            await window.ShowDialog(this);
        }
        finally
        {
            _managerOpen = false;
        }

        await _viewModel.ReloadLinksAsync();
    }

    /// <summary>Opens the settings dialog from the native application menu.</summary>
    public Task OpenSettingsFromMenuAsync(string tab) => OpenSettingsAsync(tab);

    /// <summary>Opens the standalone About page (native app menu / CLI).</summary>
    public async Task ShowAboutDialogAsync()
    {
        if (_services is null || _aboutOpen)
            return;
        _aboutOpen = true;
        try
        {
            var window = new AboutWindow(_services);
            var owner = _settingsWindow is not null ? (Window)_settingsWindow : this;
            await window.ShowDialog(owner);
        }
        finally
        {
            _aboutOpen = false;
        }
    }

    private async Task OpenSettingsAsync(string tab)
    {
        if (_services is null)
            return;
        if (_settingsWindow is { } existing)
        {
            existing.SelectTab(tab);
            existing.Activate();
            return;
        }
        if (_settingsOpen)
            return;

        _settingsOpen = true;
        try
        {
            var window = new SettingsWindow(_services, tab);
            _settingsWindow = window;
            await window.ShowDialog(this);
        }
        finally
        {
            _settingsWindow = null;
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

    private async Task<string?> PickAddToVirtualFolderAsync(int count)
    {
        if (_services is null)
            return null;
        var loc = _services.Localization;
        var virtualFolders = await _services.Repository.GetVirtualFoldersAsync();
        if (virtualFolders.Count == 0)
        {
            _viewModel?.ShowToast(loc.Get("VirtualFolderCreateFirst"), isError: true);
            return null;
        }
        var dialog = new FolderPickerWindow(
            _services,
            loc.Get("AddToVirtualFolderTitle"),
            loc.Format("AddToVirtualFolderSubtitleFormat", count),
            loc.Get("AddToVirtualFolderAction"),
            loc.Get("BatchMoveRoot"),
            ToFolderRecords(virtualFolders),
            isVirtual: true,
            includeRoot: false);
        return await dialog.ShowDialog<bool>(this) ? dialog.SelectedFolderId : null;
    }

    private async Task<string?> PickVirtualFolderMoveTargetAsync(string folderId, string folderName, string folderPath)
    {
        if (_services is null)
            return null;
        var virtualFolders = await _services.Repository.GetVirtualFoldersAsync();
        var dialog = new FolderMoveWindow(
            _services,
            folderId,
            folderPath,
            ToFolderRecords(virtualFolders),
            isVirtual: true);
        return await dialog.ShowDialog<bool>(this) ? dialog.SelectedFolderId : null;
    }

    private static IReadOnlyList<FolderRecord> ToFolderRecords(IReadOnlyList<VirtualFolderRecord> virtualFolders)
        => virtualFolders.Select(f => new FolderRecord
        {
            Id = f.Id,
            ParentId = f.ParentId,
            Name = f.Name,
            Path = f.Path,
            Depth = f.Depth,
            SortOrder = f.SortOrder,
            ImportedAtUtc = f.ImportedAtUtc,
            IsDeleted = f.IsDeleted,
            DeletedAtUtc = f.DeletedAtUtc,
            DeletedBatchId = f.DeletedBatchId,
        }).ToList();

    private async Task<bool> ConfirmConvertFolderAsync(string title, string message)
    {
        if (_services is null)
            return false;
        var loc = _services.Localization;
        var dialog = new ConfirmWindow(title, message, loc.Get("ManagerConfirm"), loc.Get("Cancel"));
        return await dialog.ShowDialog<bool>(this);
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
