using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Parsing;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private readonly List<LinkRecord> _allLinks = [];
    private readonly List<FolderRecord> _allFolders = [];
    private readonly List<VirtualFolderRecord> _allVirtualFolders = [];
    private readonly HashSet<string> _checkedIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedFolderIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedVirtualFolderIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _includedVirtualFolderIds = new(StringComparer.Ordinal);
    private bool _isMainSubfoldersCollapsed;
    private readonly List<NavigationLocation> _backHistory = [];
    private readonly List<NavigationLocation> _forwardHistory = [];
    private bool _isApplyingHistory;

    private string? _currentLinkId;
    private string _filterKind = "all";
    private string? _folderFilter;
    private string? _virtualFolderFilter;
    private string? _tagFilter;
    private string? _categoryFilter;
    private string? _domainFilter;
    private string? _statusFilter;
    private bool _onlyGitHubEnriched;
    private readonly HashSet<string> _advancedIncludeFolderIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _advancedExcludeFolderIds = new(StringComparer.Ordinal);
    private bool _suppressViewRefresh;

    private CancellationTokenSource? _analysisCts;
    private readonly List<AnalysisBatchJob> _batchJobs = [];
    private CancellationTokenSource? _checkCts;
    private CancellationTokenSource? _toastCts;
    private int _batchTotal;
    private int _batchCompleted;
    private int _batchSucceeded;
    private int _batchFailed;
    private int _batchSkipped;
    private int _batchCanceled;
    private bool _batchCancelAllRequested;
    private string? _batchLastError;
    private string? _batchWarning;
    private Func<Task>? _toastAction;
    private int _checkTotal;
    private int _checkCompleted;
    private int _checkOk;
    private int _checkBroken;
    private int _checkRestricted;

    public MainViewModel(
        AppServices services,
        IReadOnlyList<LinkRecord> initialLinks,
        IReadOnlyList<FolderRecord>? initialFolders = null,
        IReadOnlyList<VirtualFolderRecord>? initialVirtualFolders = null)
    {
        _services = services;
        _loc = services.Localization;
        _allLinks.AddRange(initialLinks);
        _allFolders.AddRange(initialFolders ?? []);
        _allVirtualFolders.AddRange(initialVirtualFolders ?? []);
        _collapsedFolderIds.UnionWith(_services.Settings.CollapsedFolderIds ?? []);
        _collapsedVirtualFolderIds.UnionWith(_services.Settings.CollapsedVirtualFolderIds ?? []);
        _isMainSubfoldersCollapsed = _services.Settings.MainSubfoldersCollapsed;
        PruneCollapsedFolders(persist: false);

        _services.SettingsChanged += OnSettingsChanged;
        _services.ProvidersChanged += OnProvidersChanged;

        RefreshSortOptions();
        RefreshFilterOptions();
        RefreshDetailFilterOptions();
        RebuildView();
    }

    /// <summary>Set by the main window so the view model can open the settings dialog.</summary>
    public Action? RequestOpenSettings { get; set; }

    /// <summary>Set by the main window; shows a confirmation dialog and returns the user's choice.</summary>
    public Func<int, Task<bool>>? ConfirmDeleteAsync { get; set; }

    /// <summary>Asks for a folder name: initialName is null for a new folder, otherwise rename mode; contextPath is the parent/old path.</summary>
    public Func<string?, string?, Task<string?>>? RequestFolderName { get; set; }

    /// <summary>Asks for a destination folder id (empty string = root) or null when cancelled.</summary>
    public Func<string, string, string, Task<string?>>? RequestFolderMoveTarget { get; set; }

    /// <summary>Asks for a destination virtual folder id (empty string = virtual root) or null when cancelled.</summary>
    public Func<string, string, string, Task<string?>>? RequestVirtualFolderMoveTarget { get; set; }

    /// <summary>Asks for a virtual folder to add the selected links to; receives the link count and returns the folder id.</summary>
    public Func<int, Task<string?>>? RequestAddToVirtualFolder { get; set; }

    /// <summary>Shows a confirmation dialog for deleting a folder subtree or virtual folder.</summary>
    public Func<string, string, Task<bool>>? ConfirmFolderDeleteAsync { get; set; }

    /// <summary>Shows a confirmation dialog before converting a folder or tag to a virtual folder.</summary>
    public Func<string, string, Task<bool>>? ConfirmConvertFolderAsync { get; set; }

    /// <summary>Asks for a destination folder id (empty string = unfiled) for the checked links; null when cancelled.</summary>
    public Func<int, Task<string?>>? RequestLinkMoveTarget { get; set; }

    /// <summary>Asks for a single line of text (title, subtitle, placeholder, confirm text); null when cancelled.</summary>
    public Func<string, string, string, string, Task<string?>>? RequestTextInput { get; set; }

    /// <summary>Shows a confirmation dialog for cleaning a single link URL.</summary>
    public Func<LinkCleanupChange, Task<bool>>? ConfirmLinkCleanupAsync { get; set; }

    /// <summary>Opens the deep cleanup panel for one selected link and returns true when its URL changed.</summary>
    public Func<string, Task<bool>>? RequestOpenCleanupPanel { get; set; }

    /// <summary>Asks for a save path (title, suggested file name, extension); null when cancelled.</summary>
    public Func<string, string, string, Task<string?>>? PickExportPath { get; set; }

    /// <summary>Set by the main window to open the offline reader for a page snapshot.</summary>
    public Action<PageSnapshotRecord>? RequestOpenReader { get; set; }

    /// <summary>Raised when filters, search or sort change so the main window scrolls the link list back to the top.</summary>
    public event Action? ListResetRequested;

    /// <summary>Raised around incremental list updates (without resetScroll) so the view can keep the top visible row anchored.</summary>
    public event Action? ListRebuildStarting;
    public event Action? ListRebuildCompleted;

    /// <summary>Raised after navigating to a link from the floating batch queue so the list can scroll it into view.</summary>
    public event Action<string>? LinkNavigationRequested;

    public BulkObservableCollection<LinkItemViewModel> Links { get; } = [];
    public ObservableCollection<AnalysisBatchItemViewModel> BatchItems { get; } = [];
    public BulkObservableCollection<FolderOptionViewModel> Folders { get; } = [];
    public BulkObservableCollection<VirtualFolderOptionViewModel> VirtualFolders { get; } = [];
    public BulkObservableCollection<MainFolderCardViewModel> Subfolders { get; } = [];
    public BulkObservableCollection<FilterOptionViewModel> Tags { get; } = [];
    public ObservableCollection<SortOptionViewModel> SortOptions { get; } = [];
    public ObservableCollection<FilterChoiceViewModel> CategoryFilters { get; } = [];
    public ObservableCollection<FilterChoiceViewModel> DomainFilters { get; } = [];
    public ObservableCollection<FilterChoiceViewModel> StatusFilters { get; } = [];
    public BulkObservableCollection<AdvancedFolderOptionViewModel> AdvancedFolders { get; } = [];

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial LinkItemViewModel? SelectedLink { get; set; }

    [ObservableProperty]
    public partial SortOptionViewModel? SelectedSort { get; set; }

    [ObservableProperty]
    public partial FilterChoiceViewModel? SelectedCategoryFilter { get; set; }

    [ObservableProperty]
    public partial FilterChoiceViewModel? SelectedDomainFilter { get; set; }

    [ObservableProperty]
    public partial FilterChoiceViewModel? SelectedStatusFilter { get; set; }

    [ObservableProperty]
    public partial bool OnlyGitHubEnriched { get; set; }

    [ObservableProperty]
    public partial int SelectedCount { get; set; }

    [ObservableProperty]
    public partial bool IsAnalyzing { get; set; }

    [ObservableProperty]
    public partial string AnalyzingProgressText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double ProgressValue { get; set; }

    [ObservableProperty]
    public partial bool IsBatchPanelOpen { get; set; }

    [ObservableProperty]
    public partial bool IsSyncingGitHub { get; set; }

    [ObservableProperty]
    public partial bool IsCheckingLinks { get; set; }

    [ObservableProperty]
    public partial bool IsCapturingSnapshot { get; set; }

    [ObservableProperty]
    public partial string CheckingProgressText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double CheckingProgressValue { get; set; }

    [ObservableProperty]
    public partial string ToastMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsToastVisible { get; set; }

    [ObservableProperty]
    public partial bool IsToastError { get; set; }

    [ObservableProperty]
    public partial string ToastActionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasToastAction { get; set; }

    // ---------------------------------------------------------------------
    // Selection & computed bindings
    // ---------------------------------------------------------------------

    public LinkItemViewModel? SelectedItem => SelectedLink;
    public bool HasSelection => SelectedLink is not null;
    public bool NoSelection => SelectedLink is null;

    // Sidebar selections (library views, folders and tags) are mutually exclusive: a folder or tag
    // selection clears the library filter, so exactly one sidebar row is highlighted at a time.
    private bool SidebarCustomSelected =>
        _folderFilter is not null || _virtualFolderFilter is not null || _tagFilter is not null;

    public bool IsAllSelected => !SidebarCustomSelected && _filterKind == "all";
    public bool IsPendingSelected => !SidebarCustomSelected && _filterKind == "pending";
    public bool IsFavoritesSelected => !SidebarCustomSelected && _filterKind == "favorites";
    public bool IsGitHubSelected => !SidebarCustomSelected && _filterKind == "github";
    public bool IsBrokenSelected => !SidebarCustomSelected && _filterKind == "broken";
    public bool IsArchivedSelected => !SidebarCustomSelected && _filterKind == "archived";

    private sealed record NavigationLocation(
        string FilterKind,
        string? FolderId,
        string? VirtualFolderId,
        string? Tag);

    public bool CanGoBack => _backHistory.Count > 0;
    public bool CanGoForward => _forwardHistory.Count > 0;

    /// <summary>
    /// Links that only live in virtual folders are outside the main library by default. They join
    /// library totals, analysis and filters only when their virtual folder is marked as included.
    /// </summary>
    private bool IsIncludedInLibrary(LinkRecord link)
        => !link.IsVirtualOnly || link.VirtualFolderIds.Any(_includedVirtualFolderIds.Contains);

    public int AllCount => _allLinks.Count(l => !l.IsArchived && IsIncludedInLibrary(l));
    public int PendingCount => _allLinks.Count(l => !l.IsArchived && IsIncludedInLibrary(l) && !l.GitHubDmca && l.AnalysisStatus is AnalysisStatus.New or AnalysisStatus.Failed);
    /// <summary>Links under the currently selected sidebar view/folder/tag (ignores search and detail filters).</summary>
    private IEnumerable<LinkRecord> EnumerateDirectoryLinks()
    {
        IEnumerable<LinkRecord> query = _allLinks;
        if (_folderFilter is not null)
        {
            var folderIds = GetFolderSubtreeIds(_folderFilter);
            query = query.Where(l => !l.IsArchived && folderIds.Contains(l.FolderId));
        }
        else if (_virtualFolderFilter is not null)
        {
            var virtualFolderIds = GetVirtualFolderSubtreeIds(_virtualFolderFilter);
            query = query.Where(l => !l.IsArchived &&
                l.VirtualFolderIds.Any(virtualFolderIds.Contains));
        }
        else if (_tagFilter is not null)
        {
            var tagFilter = _tagFilter;
            query = query.Where(l => !l.IsArchived && IsIncludedInLibrary(l) &&
                l.Tags.Any(t => string.Equals(t, tagFilter, StringComparison.OrdinalIgnoreCase)));
        }
        else
        {
            query = _filterKind switch
            {
                "pending" => query.Where(l => !l.IsArchived && IsIncludedInLibrary(l) && l.AnalysisStatus is AnalysisStatus.New or AnalysisStatus.Failed),
                "favorites" => query.Where(l => !l.IsArchived && IsIncludedInLibrary(l) && l.IsFavorite),
                "github" => query.Where(l => !l.IsArchived && IsIncludedInLibrary(l) && l.IsGitHub),
                "broken" => query.Where(l => !l.IsArchived && IsIncludedInLibrary(l) && l.LinkHealth == LinkHealthStatus.Broken),
                "archived" => query.Where(l => l.IsArchived),
                _ => query.Where(l => !l.IsArchived && IsIncludedInLibrary(l)),
            };
        }
        return ApplyAdvancedFolderFilter(query);
    }

    private IEnumerable<LinkRecord> ApplyAdvancedFolderFilter(IEnumerable<LinkRecord> query)
    {
        if (_advancedIncludeFolderIds.Count > 0)
        {
            var includeIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folderId in _advancedIncludeFolderIds)
                includeIds.UnionWith(GetFolderSubtreeIds(folderId));
            query = query.Where(l => includeIds.Contains(l.FolderId));
        }
        if (_advancedExcludeFolderIds.Count > 0)
        {
            var excludeIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folderId in _advancedExcludeFolderIds)
                excludeIds.UnionWith(GetFolderSubtreeIds(folderId));
            query = query.Where(l => !excludeIds.Contains(l.FolderId));
        }
        return query;
    }

    /// <summary>Pending (not yet analyzed or failed) links in the current directory, shown in the header and primary button.</summary>
    public int ScopedPendingCount => EnumerateDirectoryLinks()
        .Count(l => !l.GitHubDmca && l.AnalysisStatus is AnalysisStatus.New or AnalysisStatus.Failed);
    public int AnalyzedCount => EnumerateDirectoryLinks().Count(l => l.AnalysisStatus == AnalysisStatus.Done);
    public int FavoriteCount => _allLinks.Count(l => !l.IsArchived && IsIncludedInLibrary(l) && l.IsFavorite);
    public int GitHubCount => _allLinks.Count(l => !l.IsArchived && IsIncludedInLibrary(l) && l.IsGitHub);
    public int BrokenCount => _allLinks.Count(l => !l.IsArchived && IsIncludedInLibrary(l) && l.LinkHealth == LinkHealthStatus.Broken);
    public int ArchivedCount => _allLinks.Count(l => l.IsArchived);
    public int FilteredCount => Links.Count;

    public bool HasSubfolders => Subfolders.Count > 0;
    public bool IsMainSubfoldersCollapsed => _isMainSubfoldersCollapsed;
    public bool IsMainSubfoldersExpanded => !_isMainSubfoldersCollapsed;
    public bool ShowSubfoldersPanel => HasSubfolders && IsMainSubfoldersExpanded;
    public string MainSubfoldersToggleTooltip => _loc.Get(
        _isMainSubfoldersCollapsed ? "MainSubfoldersExpandTooltip" : "MainSubfoldersCollapseTooltip");
    public string SubfoldersToggleText => _loc.Format("MainSubfoldersToggleFormat", Subfolders.Count);
    public string SubfoldersHeaderText => _loc.Format(
        HasActiveLinkFilters() ? "MainSubfoldersFilteredCountFormat" : "MainSubfoldersHeaderFormat",
        Subfolders.Count);
    public bool IsLibraryEmpty => _allLinks.Count == 0 && !HasSubfolders;
    public bool IsFilteredEmpty => _allLinks.Count > 0 && Links.Count == 0 && !HasSubfolders;
    public bool HasLinks => Links.Count > 0;
    public bool HasChecked => SelectedCount > 0;
    public bool ShowCancel => IsAnalyzing;
    public bool CanToggleBatchPanel => IsAnalyzing && BatchItems.Count > 0;
    public bool IsBatchPanelVisible => CanToggleBatchPanel && IsBatchPanelOpen;
    public bool ShowCancelCheck => IsCheckingLinks;
    public bool CanCheckLinks => !IsCheckingLinks && !IsAnalyzing;
    public bool CanCaptureSnapshot => !IsCapturingSnapshot;
    public bool CanQuickMoveSelection => SelectedCount > 0 || SelectedLink is not null;

    // ---------------------------------------------------------------------
    // Bottom status bar (left: activity/view state, right: model/proxy/version)
    // ---------------------------------------------------------------------

    private static readonly string AppVersion = ResolveAppVersion();

    public int TotalLinkCount => _allLinks.Count(IsIncludedInLibrary);
    public bool IsStatusBusy => IsAnalyzing || IsCheckingLinks || IsSyncingGitHub || IsCapturingSnapshot;

    public string StatusLeftText
    {
        get
        {
            if (IsAnalyzing)
                return string.IsNullOrWhiteSpace(AnalyzingProgressText) ? _loc.Get("StatusAnalyzing") : AnalyzingProgressText;
            if (IsCheckingLinks)
                return string.IsNullOrWhiteSpace(CheckingProgressText) ? _loc.Get("StatusCheckingLinks") : CheckingProgressText;
            if (IsSyncingGitHub)
                return _loc.Get("StatusSyncingGitHub");
            if (IsCapturingSnapshot)
                return _loc.Get("StatusCapturingSnapshot");
            if (SelectedCount > 0)
                return _loc.Format("StatusSelectedFormat", SelectedCount);
            return _loc.Format("StatusReadyFormat", FilteredCount, TotalLinkCount);
        }
    }

    public string StatusLeftTooltip => CanToggleBatchPanel ? _loc.Get("AnalysisBatchStatusTooltip") : StatusLeftText;

    public string StatusModelText
    {
        get
        {
            var provider = _services.ActiveProvider;
            return provider is null
                ? _loc.Get("StatusModelNone")
                : _loc.Format("StatusModelFormat", $"{provider.Name} · {provider.Model}");
        }
    }

    public string StatusProxyText => _services.Settings.ProxyEnabled &&
                                    !string.IsNullOrWhiteSpace(_services.Settings.ProxyUrl)
        ? _loc.Get("StatusProxyOn")
        : _loc.Get("StatusProxyOff");

    public string StatusVersionText => _loc.Format("StatusVersionFormat", AppVersion);

    private static string ResolveAppVersion()
    {
        var version = typeof(MainViewModel).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(MainViewModel).Assembly.GetName().Version?.ToString()
            ?? "1.0";
        var plus = version.IndexOf('+');
        return plus >= 0 ? version[..plus] : version;
    }

    private void NotifyStatusBar()
    {
        OnPropertyChanged(nameof(TotalLinkCount));
        OnPropertyChanged(nameof(IsStatusBusy));
        OnPropertyChanged(nameof(StatusLeftText));
        OnPropertyChanged(nameof(StatusLeftTooltip));
        OnPropertyChanged(nameof(StatusModelText));
        OnPropertyChanged(nameof(StatusProxyText));
        OnPropertyChanged(nameof(StatusVersionText));
    }

    public bool HasFolders => _allFolders.Count > 0;
    public bool HasNoFolders => _allFolders.Count == 0;
    public bool HasVirtualFolders => VirtualFolders.Count > 0;
    public bool HasNoVirtualFolders => VirtualFolders.Count == 0;
    public bool HasTags => Tags.Count > 0;
    public bool HasNoTags => Tags.Count == 0;

    public bool HasFolderFilter => _folderFilter is not null;
    public bool HasVirtualFolderFilter => _virtualFolderFilter is not null;
    public bool HasTagFilter => _tagFilter is not null;
    public bool HasCategoryFilter => _categoryFilter is not null;
    public bool HasDomainFilter => _domainFilter is not null;
    public bool HasStatusFilter => _statusFilter is not null;
    public bool HasGitHubEnrichedFilter => _onlyGitHubEnriched;
    public bool HasAdvancedFolders => _allFolders.Count > 0;
    public bool HasNoAdvancedFolders => _allFolders.Count == 0;
    public bool HasAdvancedIncludeFilter => _advancedIncludeFolderIds.Count > 0;
    public bool HasAdvancedExcludeFilter => _advancedExcludeFolderIds.Count > 0;
    public bool HasAdvancedFolderFilter => HasAdvancedIncludeFilter || HasAdvancedExcludeFilter;
    public int AdvancedFilterCount => _advancedIncludeFolderIds.Count + _advancedExcludeFolderIds.Count;
    public bool HasAnyExtraFilters => HasFolderFilter || HasVirtualFolderFilter || HasTagFilter || HasCategoryFilter || HasDomainFilter || HasStatusFilter || HasGitHubEnrichedFilter || HasAdvancedFolderFilter;
    public string CategoryFilterText => _loc.Format("FilterCategoryChipPrefix", _categoryFilter ?? string.Empty);
    public string DomainFilterText => _loc.Format("FilterDomainChipPrefix", _domainFilter ?? string.Empty);
    public string StatusFilterText => _loc.Format(
        "FilterStatusChipPrefix",
        StatusFilters.FirstOrDefault(o => string.Equals(o.Key, _statusFilter, StringComparison.Ordinal))?.DisplayName ?? string.Empty);
    public string GitHubEnrichedFilterText => _loc.Get("FilterGitHubEnriched");
    private string BuildAdvancedFolderText(bool included)
    {
        var source = included ? _advancedIncludeFolderIds : _advancedExcludeFolderIds;
        var selected = AdvancedFolders.Where(o => source.Contains(o.Key)).ToList();
        if (selected.Count == 0)
            return string.Empty;
        var names = string.Join("、", selected.Take(2).Select(o => o.DisplayName));
        if (selected.Count > 2)
            names = _loc.Format("FilterAdvancedMoreFormat", names, selected.Count - 2);
        return _loc.Format(included ? "FilterAdvancedIncludeChipFormat" : "FilterAdvancedExcludeChipFormat", names);
    }

    private string BuildAdvancedFolderTooltip(bool included)
    {
        var source = included ? _advancedIncludeFolderIds : _advancedExcludeFolderIds;
        var selected = AdvancedFolders.Where(o => source.Contains(o.Key)).ToList();
        return selected.Count == 0
            ? string.Empty
            : string.Join("  ·  ", selected.Select(o => o.Tooltip));
    }

    public string AdvancedIncludeFilterText => BuildAdvancedFolderText(included: true);
    public string AdvancedIncludeFilterTooltip => BuildAdvancedFolderTooltip(included: true);
    public string AdvancedExcludeFilterText => BuildAdvancedFolderText(included: false);
    public string AdvancedExcludeFilterTooltip => BuildAdvancedFolderTooltip(included: false);
    public string FolderFilterText => _folderFilter is null
        ? string.Empty
        : _allFolders.FirstOrDefault(f => string.Equals(f.Id, _folderFilter, StringComparison.Ordinal))?.Path
          ?? _allFolders.FirstOrDefault(f => string.Equals(f.Id, _folderFilter, StringComparison.Ordinal))?.Name
          ?? string.Empty;
    public string VirtualFolderFilterText => _virtualFolderFilter is null
        ? string.Empty
        : _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, _virtualFolderFilter, StringComparison.Ordinal))?.Path
          ?? _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, _virtualFolderFilter, StringComparison.Ordinal))?.Name
          ?? string.Empty;
    public string TagFilterText => _tagFilter ?? string.Empty;

    public string HeaderTitle
    {
        get
        {
            if (_folderFilter is not null)
            {
                var folder = _allFolders.FirstOrDefault(f => string.Equals(f.Id, _folderFilter, StringComparison.Ordinal));
                if (folder is not null)
                    return folder.Name;
            }
            if (_virtualFolderFilter is not null)
            {
                var virtualFolder = _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, _virtualFolderFilter, StringComparison.Ordinal));
                if (virtualFolder is not null)
                    return virtualFolder.Name;
            }
            if (_tagFilter is not null)
                return "#" + _tagFilter;
            return _filterKind switch
            {
                "pending" => _loc.Get("HeaderPendingTitle"),
                "favorites" => _loc.Get("HeaderFavoritesTitle"),
                "github" => _loc.Get("HeaderGitHubTitle"),
                "broken" => _loc.Get("HeaderBrokenTitle"),
                "archived" => _loc.Get("HeaderArchivedTitle"),
                _ => _loc.Get("HeaderAllTitle"),
            };
        }
    }

    public string HeaderSubtitle => _loc.Format("HeaderSubtitleFormat", AnalyzedCount, ScopedPendingCount);
    public string HeaderCountText => _loc.Format("HeaderCountFormat", FilteredCount);
    public string SelectedCountText => _loc.Format("SelectedCountFormat", SelectedCount);

    public string CurrentModelText
    {
        get
        {
            var provider = _services.ActiveProvider;
            return provider is null
                ? _loc.Get("NoProvider")
                : _loc.Format("CurrentModelLabel", $"{provider.Name} · {provider.Model}");
        }
    }

    public bool HasActiveProvider => _services.ActiveProvider is not null;
    public bool IsManualSort => SelectedSort?.Key == "manual";
    public bool ShowAnalyzeButton => AllCount > 0 || IsAnalyzing || _virtualFolderFilter is not null;
    public bool PrimaryButtonEnabled => !IsAnalyzing && (SelectedCount > 0 || ScopedPendingCount > 0);

    public string AnalyzePrimaryLabel
    {
        get
        {
            if (SelectedCount > 0)
                return _loc.Format("AnalyzeSelectedFormat", SelectedCount);
            if (ScopedPendingCount > 0)
                return _loc.Format("AnalyzePendingFormat", ScopedPendingCount);
            return _loc.Get(AllCount == 0 && _virtualFolderFilter is null ? "DetailAnalyze" : "AllAnalyzed");
        }
    }

    public bool IsDetailAnalyzeEnabled => !IsAnalyzing && SelectedLink is not null && !SelectedLink.IsDmca;
    public bool CanSyncGitHub => !IsSyncingGitHub && SelectedLink is { HasGitHubRepo: true };

    // ---------------------------------------------------------------------
    // Property change hooks
    // ---------------------------------------------------------------------

    partial void OnSearchQueryChanged(string value)
    {
        if (!_suppressViewRefresh)
            RebuildView(resetScroll: true);
    }

    partial void OnSelectedSortChanged(SortOptionViewModel? value)
    {
        if (!_suppressViewRefresh)
        {
            OnPropertyChanged(nameof(IsManualSort));
            RebuildView(resetScroll: true);
        }
    }

    partial void OnSelectedCategoryFilterChanged(FilterChoiceViewModel? value)
    {
        if (_suppressViewRefresh)
            return;
        _categoryFilter = value is null || value.Key == "all" ? null : value.Key;
        RebuildView(resetScroll: true);
    }

    partial void OnSelectedDomainFilterChanged(FilterChoiceViewModel? value)
    {
        if (_suppressViewRefresh)
            return;
        _domainFilter = value is null || value.Key == "all" ? null : value.Key;
        RebuildView(resetScroll: true);
    }

    partial void OnSelectedStatusFilterChanged(FilterChoiceViewModel? value)
    {
        if (_suppressViewRefresh)
            return;
        _statusFilter = value is null || value.Key == "all" ? null : value.Key;
        RebuildView(resetScroll: true);
    }

    partial void OnOnlyGitHubEnrichedChanged(bool value)
    {
        if (_suppressViewRefresh)
            return;
        _onlyGitHubEnriched = value;
        RebuildView(resetScroll: true);
    }

    partial void OnSelectedLinkChanged(LinkItemViewModel? value)
    {
        if (_suppressViewRefresh)
            return;

        foreach (var item in Links)
            item.IsCurrent = ReferenceEquals(item, value);
        _currentLinkId = value?.Id;
        NotifySelectedChanged();
        if (value is not null)
            _ = LoadHistoryAsync(value);
    }

    private async Task LoadHistoryAsync(LinkItemViewModel item)
    {
        try
        {
            var analysis = await _services.Repository.GetAnalysisHistoryAsync(item.Id);
            var pages = await _services.Repository.GetPageSnapshotsAsync(item.Id);
            if (!ReferenceEquals(SelectedLink, item))
                return;
            item.SetHistory(analysis, pages, ApplyHistoryAsync, OpenPageReader);
        }
        catch (Exception)
        {
            // History is auxiliary; never let a history query break link selection.
        }
    }

    private void OpenPageReader(PageSnapshotRecord record) => RequestOpenReader?.Invoke(record);

    private async Task ApplyHistoryAsync(long historyId)
    {
        var linkId = SelectedLink?.Id;
        if (linkId is null)
            return;
        try
        {
            var applied = await _services.Repository.ApplyAnalysisHistoryAsync(historyId);
            if (!applied)
            {
                ShowToast(_loc.Get("ToastHistoryApplyFailed"), isError: true);
                return;
            }
            await ReloadLinksAsync(linkId);
            ShowToast(_loc.Get("ToastHistoryApplied"));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task ToggleArchiveSelectedAsync()
    {
        if (SelectedLink is null)
            return;
        var record = _allLinks.FirstOrDefault(l => l.Id == SelectedLink.Id);
        if (record is null)
            return;
        var target = !record.IsArchived;
        try
        {
            await _services.Repository.SetArchivedAsync(record.Id, target);
            ApplyArchiveToMemory(record.Id, target);
            ShowToast(
                _loc.Get(target ? "ToastArchived" : "ToastUnarchived"),
                actionText: _loc.Get("ToastUndo"),
                action: async () =>
                {
                    await _services.Repository.SetArchivedAsync(record.Id, !target);
                    ApplyArchiveToMemory(record.Id, !target);
                    ShowToast(_loc.Get(target ? "ToastUnarchived" : "ToastArchived"));
                });
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    private void ApplyArchiveToMemory(string linkId, bool isArchived)
    {
        var index = _allLinks.FindIndex(l => string.Equals(l.Id, linkId, StringComparison.Ordinal));
        if (index >= 0)
        {
            var current = _allLinks[index];
            if (current.IsArchived != isArchived)
            {
                var updated = current.Clone();
                updated.IsArchived = isArchived;
                updated.ArchivedAtUtc = isArchived ? DateTimeOffset.UtcNow : null;
                _allLinks[index] = updated;
            }
        }

        _currentLinkId = linkId;
        RebuildView();
    }

    partial void OnAnalyzingProgressTextChanged(string value) => NotifyStatusBar();

    partial void OnCheckingProgressTextChanged(string value) => NotifyStatusBar();

    partial void OnIsAnalyzingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowCancel));
        OnPropertyChanged(nameof(ShowAnalyzeButton));
        OnPropertyChanged(nameof(IsDetailAnalyzeEnabled));
        OnPropertyChanged(nameof(PrimaryButtonEnabled));
        OnPropertyChanged(nameof(AnalyzePrimaryLabel));
        NotifyBatchPanelState();
        NotifyStatusBar();
    }

    partial void OnIsBatchPanelOpenChanged(bool value) => NotifyBatchPanelState();

    private void NotifyBatchPanelState()
    {
        OnPropertyChanged(nameof(CanToggleBatchPanel));
        OnPropertyChanged(nameof(IsBatchPanelVisible));
        OnPropertyChanged(nameof(StatusLeftTooltip));
    }

    partial void OnIsSyncingGitHubChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSyncGitHub));
        NotifyStatusBar();
    }

    partial void OnIsCheckingLinksChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowCancelCheck));
        OnPropertyChanged(nameof(CanCheckLinks));
        NotifyStatusBar();
    }

    partial void OnIsCapturingSnapshotChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCaptureSnapshot));
        NotifyStatusBar();
    }

    private void NotifySelectedChanged()
    {
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(NoSelection));
        OnPropertyChanged(nameof(IsDetailAnalyzeEnabled));
        OnPropertyChanged(nameof(CanSyncGitHub));
        OnPropertyChanged(nameof(CanQuickMoveSelection));
    }

    partial void OnSelectedCountChanged(int value)
    {
        OnPropertyChanged(nameof(CanQuickMoveSelection));
        NotifyStatusBar();
    }

    private void NotifyFilterFlags()
    {
        OnPropertyChanged(nameof(IsAllSelected));
        OnPropertyChanged(nameof(IsPendingSelected));
        OnPropertyChanged(nameof(IsFavoritesSelected));
        OnPropertyChanged(nameof(IsGitHubSelected));
        OnPropertyChanged(nameof(IsBrokenSelected));
        OnPropertyChanged(nameof(IsArchivedSelected));
    }

    private void NotifyComputedState()
    {
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(ScopedPendingCount));
        OnPropertyChanged(nameof(AnalyzedCount));
        OnPropertyChanged(nameof(FavoriteCount));
        OnPropertyChanged(nameof(GitHubCount));
        OnPropertyChanged(nameof(BrokenCount));
        OnPropertyChanged(nameof(ArchivedCount));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(HeaderCountText));
        OnPropertyChanged(nameof(CurrentModelText));
        OnPropertyChanged(nameof(HasActiveProvider));
        NotifyStatusBar();
        OnPropertyChanged(nameof(ShowAnalyzeButton));
        OnPropertyChanged(nameof(PrimaryButtonEnabled));
        OnPropertyChanged(nameof(AnalyzePrimaryLabel));
        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(HasLinks));
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(HasNoFolders));
        OnPropertyChanged(nameof(HasVirtualFolders));
        OnPropertyChanged(nameof(HasNoVirtualFolders));
        OnPropertyChanged(nameof(HasSubfolders));
        OnPropertyChanged(nameof(ShowSubfoldersPanel));
        OnPropertyChanged(nameof(SubfoldersToggleText));
        OnPropertyChanged(nameof(SubfoldersHeaderText));
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(HasNoTags));
        OnPropertyChanged(nameof(HasFolderFilter));
        OnPropertyChanged(nameof(HasVirtualFolderFilter));
        OnPropertyChanged(nameof(HasTagFilter));
        OnPropertyChanged(nameof(HasCategoryFilter));
        OnPropertyChanged(nameof(HasDomainFilter));
        OnPropertyChanged(nameof(HasStatusFilter));
        OnPropertyChanged(nameof(HasGitHubEnrichedFilter));
        OnPropertyChanged(nameof(HasAdvancedFolders));
        OnPropertyChanged(nameof(HasNoAdvancedFolders));
        OnPropertyChanged(nameof(HasAdvancedIncludeFilter));
        OnPropertyChanged(nameof(HasAdvancedExcludeFilter));
        OnPropertyChanged(nameof(HasAdvancedFolderFilter));
        OnPropertyChanged(nameof(AdvancedFilterCount));
        OnPropertyChanged(nameof(AdvancedIncludeFilterText));
        OnPropertyChanged(nameof(AdvancedIncludeFilterTooltip));
        OnPropertyChanged(nameof(AdvancedExcludeFilterText));
        OnPropertyChanged(nameof(AdvancedExcludeFilterTooltip));
        OnPropertyChanged(nameof(HasAnyExtraFilters));
        OnPropertyChanged(nameof(FolderFilterText));
        OnPropertyChanged(nameof(VirtualFolderFilterText));
        OnPropertyChanged(nameof(TagFilterText));
        OnPropertyChanged(nameof(CategoryFilterText));
        OnPropertyChanged(nameof(DomainFilterText));
        OnPropertyChanged(nameof(StatusFilterText));
        OnPropertyChanged(nameof(GitHubEnrichedFilterText));
        OnPropertyChanged(nameof(IsDetailAnalyzeEnabled));
        OnPropertyChanged(nameof(CanSyncGitHub));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(ShowCancelCheck));
        OnPropertyChanged(nameof(CanCheckLinks));
        OnPropertyChanged(nameof(CanCaptureSnapshot));
        OnPropertyChanged(nameof(IsManualSort));
    }

    public IReadOnlyList<string> GetCheckedIds() => _checkedIds.ToList();

    // ---------------------------------------------------------------------
    // Filtering, sorting & options
    // ---------------------------------------------------------------------

    private void RefreshSortOptions()
    {
        var activeKey = SelectedSort?.Key ?? "recent";
        _suppressViewRefresh = true;
        SortOptions.Clear();
        SortOptions.Add(new SortOptionViewModel("recent", _loc.Get("SortRecent")));
        SortOptions.Add(new SortOptionViewModel("original", _loc.Get("SortOriginal")));
        SortOptions.Add(new SortOptionViewModel("manual", _loc.Get("SortManual")));
        SortOptions.Add(new SortOptionViewModel("title", _loc.Get("SortTitle")));
        SortOptions.Add(new SortOptionViewModel("stars", _loc.Get("SortStars")));
        SelectedSort = SortOptions.FirstOrDefault(o => o.Key == activeKey) ?? SortOptions[0];
        _suppressViewRefresh = false;
    }

    private void RefreshFilterOptions()
    {
        RefreshFolderOptions();
        RefreshVirtualFolderOptions();
        RefreshTagOptions();
        NotifyFilterFlags();
    }

    private Dictionary<string, int> ComputeFolderCounts()
    {
        var childrenByParent = GetFolderChildren();
        var directCounts = _allLinks
            .Where(l => !string.IsNullOrEmpty(l.FolderId))
            .GroupBy(l => l.FolderId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int CountFor(string folderId)
        {
            if (counts.TryGetValue(folderId, out var cached))
                return cached;
            var total = directCounts.GetValueOrDefault(folderId);
            if (childrenByParent.TryGetValue(folderId, out var children))
            {
                foreach (var child in children)
                    total += CountFor(child.Id);
            }
            counts[folderId] = total;
            return total;
        }

        foreach (var folder in _allFolders)
            CountFor(folder.Id);
        return counts;
    }

    private void RefreshFolderOptions()
    {
        var childrenByParent = GetFolderChildren();
        var folderCounts = ComputeFolderCounts();

        var folderRows = new List<FolderOptionViewModel>();
        void AppendFolders(string parentId, int depth)
        {
            if (!childrenByParent.TryGetValue(parentId, out var children))
                return;
            foreach (var folder in children)
            {
                var hasChildren = childrenByParent.TryGetValue(folder.Id, out var nested) && nested.Count > 0;
                var isExpanded = !_collapsedFolderIds.Contains(folder.Id);
                folderRows.Add(new FolderOptionViewModel(
                    folder.Id,
                    folder.Name,
                    folder.Path,
                    depth,
                    folderCounts.GetValueOrDefault(folder.Id),
                    string.Equals(_folderFilter, folder.Id, StringComparison.Ordinal),
                    hasChildren,
                    isExpanded,
                    new FolderOptionActions(
                        ToggleFolder,
                        ToggleFolderExpanded,
                        CreateSubfolderAsync,
                        RenameFolderAsync,
                        MoveFolderAsync,
                        DeleteFolderAsync,
                        ConvertFolderToVirtualAsync)));
                if (hasChildren && isExpanded)
                    AppendFolders(folder.Id, depth + 1);
            }
        }
        AppendFolders(string.Empty, 0);
        Folders.ReplaceAll(folderRows);

        _advancedIncludeFolderIds.RemoveWhere(id => _allFolders.All(f => !string.Equals(f.Id, id, StringComparison.Ordinal)));
        _advancedExcludeFolderIds.RemoveWhere(id => _allFolders.All(f => !string.Equals(f.Id, id, StringComparison.Ordinal)));
        var advancedRows = new List<AdvancedFolderOptionViewModel>();
        void AppendAdvancedFolders(string parentId, int depth)
        {
            if (!childrenByParent.TryGetValue(parentId, out var children))
                return;
            foreach (var folder in children)
            {
                advancedRows.Add(new AdvancedFolderOptionViewModel(
                    folder.Id,
                    folder.Name,
                    folder.Path,
                    depth,
                    folderCounts.GetValueOrDefault(folder.Id),
                    _advancedIncludeFolderIds.Contains(folder.Id),
                    _advancedExcludeFolderIds.Contains(folder.Id),
                    ToggleAdvancedInclude,
                    ToggleAdvancedExclude));
                AppendAdvancedFolders(folder.Id, depth + 1);
            }
        }
        AppendAdvancedFolders(string.Empty, 0);
        AdvancedFolders.ReplaceAll(advancedRows);
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(HasNoFolders));
        OnPropertyChanged(nameof(HasAdvancedFolders));
        OnPropertyChanged(nameof(HasNoAdvancedFolders));
    }

    private void UpdateFolderCounts()
    {
        if (Folders.Count == 0 && AdvancedFolders.Count == 0)
            return;
        var folderCounts = ComputeFolderCounts();
        foreach (var folder in Folders)
            folder.Count = folderCounts.GetValueOrDefault(folder.Key);
        foreach (var folder in AdvancedFolders)
            folder.Count = folderCounts.GetValueOrDefault(folder.Key);
    }

    private Dictionary<string, List<VirtualFolderRecord>> GetVirtualFolderChildren()
        => _allVirtualFolders
            .GroupBy(f => f.ParentId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(f => f.SortOrder)
                    .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList(),
                StringComparer.Ordinal);

    private HashSet<string> GetVirtualFolderSubtreeIds(string folderId)
    {
        var childrenByParent = GetVirtualFolderChildren();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(folderId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!ids.Add(current))
                continue;
            if (childrenByParent.TryGetValue(current, out var children))
            {
                foreach (var child in children)
                    pending.Push(child.Id);
            }
        }
        return ids;
    }

    private Dictionary<string, int> ComputeVirtualFolderCounts()
    {
        var childrenByParent = GetVirtualFolderChildren();
        var directCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var link in _allLinks)
        {
            foreach (var folderId in link.VirtualFolderIds.Distinct(StringComparer.Ordinal))
                directCounts[folderId] = directCounts.GetValueOrDefault(folderId) + 1;
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int CountFor(string folderId)
        {
            if (counts.TryGetValue(folderId, out var cached))
                return cached;
            var total = directCounts.GetValueOrDefault(folderId);
            if (childrenByParent.TryGetValue(folderId, out var children))
            {
                foreach (var child in children)
                    total += CountFor(child.Id);
            }
            counts[folderId] = total;
            return total;
        }

        foreach (var folder in _allVirtualFolders)
            CountFor(folder.Id);
        return counts;
    }

    private void RefreshIncludedVirtualFolderIds()
    {
        _includedVirtualFolderIds.Clear();
        foreach (var folder in _allVirtualFolders)
        {
            if (folder.IncludeInTotalsAndAnalysis)
                _includedVirtualFolderIds.Add(folder.Id);
        }
    }

    private void RefreshVirtualFolderOptions()
    {
        RefreshIncludedVirtualFolderIds();
        var childrenByParent = GetVirtualFolderChildren();
        var folderCounts = ComputeVirtualFolderCounts();
        var badge = _loc.Get("VirtualFolderBadge");
        var rows = new List<VirtualFolderOptionViewModel>();
        void AppendVirtualFolders(string parentId, int depth)
        {
            if (!childrenByParent.TryGetValue(parentId, out var children))
                return;
            foreach (var folder in children)
            {
                var hasChildren = childrenByParent.TryGetValue(folder.Id, out var nested) && nested.Count > 0;
                var isExpanded = !_collapsedVirtualFolderIds.Contains(folder.Id);
                rows.Add(new VirtualFolderOptionViewModel(
                    folder.Id,
                    folder.Name,
                    folder.Path,
                    depth,
                    folderCounts.GetValueOrDefault(folder.Id),
                    string.Equals(_virtualFolderFilter, folder.Id, StringComparison.Ordinal),
                    hasChildren,
                    isExpanded,
                    badge,
                    folder.IncludeInTotalsAndAnalysis,
                    new VirtualFolderOptionActions(
                        ToggleVirtualFolder,
                        ToggleVirtualFolderExpanded,
                        CreateVirtualSubfolderAsync,
                        RenameVirtualFolderAsync,
                        MoveVirtualFolderAsync,
                        DeleteVirtualFolderAsync,
                        QuickAddToVirtualFolderAsync,
                        ToggleVirtualFolderIncludeInTotalsAsync)));
                if (hasChildren && isExpanded)
                    AppendVirtualFolders(folder.Id, depth + 1);
            }
        }
        AppendVirtualFolders(string.Empty, 0);
        VirtualFolders.ReplaceAll(rows);
        OnPropertyChanged(nameof(HasVirtualFolders));
        OnPropertyChanged(nameof(HasNoVirtualFolders));
    }

    private void UpdateVirtualFolderCounts()
    {
        if (VirtualFolders.Count == 0)
            return;
        var counts = ComputeVirtualFolderCounts();
        foreach (var folder in VirtualFolders)
            folder.Count = counts.GetValueOrDefault(folder.Key);
    }

    private void RefreshTagOptions()
    {
        var desired = _allLinks
            .Where(IsIncludedInLibrary)
            .SelectMany(l => l.Tags)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Count: g.Count()))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (Tags.Count == 0)
        {
            if (desired.Count > 0)
            {
                Tags.ReplaceAll(desired.Select(tag => new FilterOptionViewModel(
                    tag.Name,
                    "#" + tag.Name,
                    tag.Count,
                    string.Equals(_tagFilter, tag.Name, StringComparison.OrdinalIgnoreCase),
                    "#" + tag.Name,
                    ToggleTag)));
            }
            return;
        }

        var existing = new Dictionary<string, FilterOptionViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in Tags)
            existing[tag.Key] = tag;

        var desiredKeys = new HashSet<string>(desired.Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
        for (var i = Tags.Count - 1; i >= 0; i--)
        {
            if (!desiredKeys.Contains(Tags[i].Key))
                Tags.RemoveAt(i);
        }

        foreach (var (name, count) in desired)
        {
            if (existing.TryGetValue(name, out var tag))
            {
                tag.Count = count;
                var isSelected = string.Equals(_tagFilter, name, StringComparison.OrdinalIgnoreCase);
                if (tag.IsSelected != isSelected)
                    tag.IsSelected = isSelected;
            }
            else
            {
                Tags.Add(new FilterOptionViewModel(
                    name,
                    "#" + name,
                    count,
                    string.Equals(_tagFilter, name, StringComparison.OrdinalIgnoreCase),
                    "#" + name,
                    ToggleTag));
            }
        }
    }

    private void UpdateSidebarSelectionFlags()
    {
        NotifyFilterFlags();
        foreach (var folder in Folders)
            folder.IsSelected = _folderFilter is not null &&
                                string.Equals(folder.Key, _folderFilter, StringComparison.Ordinal);
        foreach (var folder in VirtualFolders)
            folder.IsSelected = _virtualFolderFilter is not null &&
                                string.Equals(folder.Key, _virtualFolderFilter, StringComparison.Ordinal);
        foreach (var tag in Tags)
            tag.IsSelected = _tagFilter is not null &&
                             string.Equals(tag.Key, _tagFilter, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshDetailFilterOptions()
    {
        _suppressViewRefresh = true;
        try
        {
            // Aggregate categories and domains in one pass and update existing rows in place so
            // combo boxes are not rebuilt after every delete/edit operation.
            var categoryCounts = new Dictionary<string, (string Name, int Count)>(StringComparer.OrdinalIgnoreCase);
            var domainCounts = new Dictionary<string, (string Name, int Count)>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in _allLinks)
            {
                var category = (link.Category ?? string.Empty).Trim();
                if (category.Length > 0)
                {
                    categoryCounts[category] = categoryCounts.TryGetValue(category, out var catEntry)
                        ? (catEntry.Name, catEntry.Count + 1)
                        : (category, 1);
                }

                var domain = (link.Domain ?? string.Empty).Trim();
                if (domain.Length > 0)
                {
                    domainCounts[domain] = domainCounts.TryGetValue(domain, out var domainEntry)
                        ? (domainEntry.Name, domainEntry.Count + 1)
                        : (domain, 1);
                }
            }

            var categories = categoryCounts.Values
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var categoryDesired = new List<(string Key, string DisplayName)>(categories.Count + 1)
            {
                ("all", _loc.Get("FilterCategoryAll")),
            };
            foreach (var category in categories)
                categoryDesired.Add((category.Name, _loc.Format("FilterCategoryOptionFormat", category.Name, category.Count)));
            SyncFilterChoices(CategoryFilters, categoryDesired);
            SelectedCategoryFilter = CategoryFilters.FirstOrDefault(o => string.Equals(o.Key, _categoryFilter, StringComparison.OrdinalIgnoreCase))
                                     ?? CategoryFilters[0];
            if (SelectedCategoryFilter.Key == "all")
                _categoryFilter = null;

            var domains = domainCounts.Values
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(80)
                .ToList();
            var domainDesired = new List<(string Key, string DisplayName)>(domains.Count + 1)
            {
                ("all", _loc.Get("FilterDomainAll")),
            };
            foreach (var domain in domains)
                domainDesired.Add((domain.Name, _loc.Format("FilterDomainOptionFormat", domain.Name, domain.Count)));
            SyncFilterChoices(DomainFilters, domainDesired);
            SelectedDomainFilter = DomainFilters.FirstOrDefault(o => string.Equals(o.Key, _domainFilter, StringComparison.OrdinalIgnoreCase))
                                   ?? DomainFilters[0];
            if (SelectedDomainFilter.Key == "all")
                _domainFilter = null;

            var statusKey = _statusFilter ?? "all";
            var statusDesired = new List<(string Key, string DisplayName)>
            {
                ("all", _loc.Get("FilterStatusAll")),
                ("new", _loc.Get("FilterStatusNew")),
                ("done", _loc.Get("FilterStatusDone")),
                ("failed", _loc.Get("FilterStatusFailed")),
            };
            SyncFilterChoices(StatusFilters, statusDesired);
            SelectedStatusFilter = StatusFilters.FirstOrDefault(o => string.Equals(o.Key, statusKey, StringComparison.Ordinal)) ?? StatusFilters[0];
            _statusFilter = SelectedStatusFilter.Key == "all" ? null : SelectedStatusFilter.Key;

            OnlyGitHubEnriched = _onlyGitHubEnriched;
        }
        finally
        {
            _suppressViewRefresh = false;
        }
    }

    private static void SyncFilterChoices(
        ObservableCollection<FilterChoiceViewModel> collection,
        IReadOnlyList<(string Key, string DisplayName)> desired)
    {
        var existing = new Dictionary<string, FilterChoiceViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in collection)
            existing[item.Key] = item;

        for (var i = 0; i < desired.Count; i++)
        {
            var (key, displayName) = desired[i];
            if (existing.TryGetValue(key, out var item))
            {
                if (!string.Equals(item.DisplayName, displayName, StringComparison.Ordinal))
                    item.DisplayName = displayName;
                var currentIndex = collection.IndexOf(item);
                if (currentIndex != i)
                    collection.Move(currentIndex, i);
                continue;
            }

            item = new FilterChoiceViewModel(key, displayName);
            existing[key] = item;
            collection.Insert(i, item);
        }

        while (collection.Count > desired.Count)
            collection.RemoveAt(collection.Count - 1);
    }

    private void ResetDetailFilterSelections()
    {
        _categoryFilter = null;
        _domainFilter = null;
        _statusFilter = null;
        _onlyGitHubEnriched = false;
        _advancedIncludeFolderIds.Clear();
        _advancedExcludeFolderIds.Clear();
        _suppressViewRefresh = true;
        try
        {
            if (CategoryFilters.Count > 0)
                SelectedCategoryFilter = CategoryFilters[0];
            if (DomainFilters.Count > 0)
                SelectedDomainFilter = DomainFilters[0];
            if (StatusFilters.Count > 0)
                SelectedStatusFilter = StatusFilters[0];
            OnlyGitHubEnriched = false;
        }
        finally
        {
            _suppressViewRefresh = false;
        }
        foreach (var item in AdvancedFolders)
        {
            item.IsIncluded = false;
            item.IsExcluded = false;
        }
    }

    private void SyncAdvancedFolderItem(string key)
    {
        foreach (var item in AdvancedFolders)
        {
            if (!string.Equals(item.Key, key, StringComparison.Ordinal))
                continue;
            item.IsIncluded = _advancedIncludeFolderIds.Contains(key);
            item.IsExcluded = _advancedExcludeFolderIds.Contains(key);
        }
    }

    private void ToggleAdvancedInclude(string key)
    {
        if (!_advancedIncludeFolderIds.Remove(key))
        {
            _advancedExcludeFolderIds.Remove(key);
            _advancedIncludeFolderIds.Add(key);
        }
        SyncAdvancedFolderItem(key);
        RebuildView(resetScroll: true);
    }

    private void ToggleAdvancedExclude(string key)
    {
        if (!_advancedExcludeFolderIds.Remove(key))
        {
            _advancedIncludeFolderIds.Remove(key);
            _advancedExcludeFolderIds.Add(key);
        }
        SyncAdvancedFolderItem(key);
        RebuildView(resetScroll: true);
    }

    [RelayCommand]
    private void ResetAdvancedFilter()
    {
        _advancedIncludeFolderIds.Clear();
        _advancedExcludeFolderIds.Clear();
        foreach (var item in AdvancedFolders)
        {
            item.IsIncluded = false;
            item.IsExcluded = false;
        }
        RebuildView(resetScroll: true);
    }

    private void ToggleFolder(string key)
    {
        var nextFolder = string.Equals(_folderFilter, key, StringComparison.Ordinal) ? null : key;
        NavigateToLocation(new NavigationLocation("all", nextFolder, null, null));
    }

    private void ToggleFolderExpanded(string key)
    {
        if (!_collapsedFolderIds.Add(key))
            _collapsedFolderIds.Remove(key);
        PersistCollapsedFolders();
        RefreshFolderOptions();
    }

    public void ExpandFolder(string folderId)
    {
        if (_collapsedFolderIds.Remove(folderId))
            PersistCollapsedFolders();
    }

    private void OpenFolderFromMain(string folderId)
    {
        if (_allFolders.All(f => !string.Equals(f.Id, folderId, StringComparison.Ordinal)))
            return;
        NavigateToLocation(new NavigationLocation("all", folderId, null, null));
    }

    private void PruneCollapsedFolders(bool persist = true)
    {
        var validFolderIds = _allFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var validVirtualFolderIds = _allVirtualFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var changed = _collapsedFolderIds.RemoveWhere(id => !validFolderIds.Contains(id)) > 0;
        changed |= _collapsedVirtualFolderIds.RemoveWhere(id => !validVirtualFolderIds.Contains(id)) > 0;
        if (changed && persist)
            PersistCollapsedFolders();
    }

    private void PersistCollapsedFolders()
    {
        try
        {
            _services.SaveLocalSettings(settings =>
            {
                settings.CollapsedFolderIds = _collapsedFolderIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
                settings.CollapsedVirtualFolderIds = _collapsedVirtualFolderIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
            });
        }
        catch (Exception)
        {
            // Expansion state is a best-effort UI preference; the tree still works in memory.
        }
    }

    [RelayCommand]
    private void ToggleMainSubfolders()
    {
        _isMainSubfoldersCollapsed = !_isMainSubfoldersCollapsed;
        OnPropertyChanged(nameof(IsMainSubfoldersCollapsed));
        OnPropertyChanged(nameof(IsMainSubfoldersExpanded));
        OnPropertyChanged(nameof(ShowSubfoldersPanel));
        OnPropertyChanged(nameof(MainSubfoldersToggleTooltip));
        try
        {
            _services.SaveLocalSettings(settings => settings.MainSubfoldersCollapsed = _isMainSubfoldersCollapsed);
        }
        catch (Exception)
        {
            // Collapsing is a best-effort UI preference; the section still works in memory.
        }
    }

    [RelayCommand]
    private Task CreateRootFolderAsync() => CreateFolderCoreAsync(null, string.Empty);

    private Task CreateSubfolderAsync(string folderId)
    {
        var parent = _allFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        return CreateFolderCoreAsync(folderId, parent?.Path ?? string.Empty);
    }

    private async Task CreateFolderCoreAsync(string? parentId, string contextPath)
    {
        if (RequestFolderName is null)
            return;
        var name = await RequestFolderName(null, contextPath);
        if (string.IsNullOrWhiteSpace(name))
            return;

        try
        {
            var created = await _services.Repository.AddFolderAsync(parentId, name.Trim());
            if (_allFolders.All(f => !string.Equals(f.Id, created.Id, StringComparison.Ordinal)))
                _allFolders.Add(created);
            if (!string.IsNullOrEmpty(parentId) && _collapsedFolderIds.Remove(parentId))
                PersistCollapsedFolders();
            RefreshFolderOptions();
            NotifyFilterFlags();
            RebuildView();
            ShowToast(_loc.Get("ToastFolderCreated"));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private async Task RenameFolderAsync(string folderId)
    {
        if (RequestFolderName is null)
            return;
        var folder = _allFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        var name = await RequestFolderName(folder.Name, folder.Path);
        if (name is null)
            return;
        name = name.Trim();
        if (name.Length == 0 || string.Equals(name, folder.Name, StringComparison.Ordinal))
            return;

        try
        {
            await _services.Repository.RenameFolderAsync(folderId, name);
            await RefreshFoldersAndLinkPathsAsync();
            ShowToast(_loc.Get("ToastFolderRenamed"));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private async Task MoveFolderAsync(string folderId)
    {
        if (RequestFolderMoveTarget is null)
            return;
        var folder = _allFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        var targetId = await RequestFolderMoveTarget(folder.Id, folder.Name, folder.Path);
        if (targetId is null || string.Equals(targetId, folder.ParentId, StringComparison.Ordinal))
            return;

        try
        {
            await _services.Repository.MoveFolderAsync(folderId, targetId);
            if (!string.IsNullOrEmpty(targetId) && _collapsedFolderIds.Remove(targetId))
                PersistCollapsedFolders();
            await RefreshFoldersAndLinkPathsAsync();
            ShowToast(_loc.Get("ToastFolderMoved"));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private async Task DeleteFolderAsync(string folderId)
    {
        var folder = _allFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        var subtreeIds = GetFolderSubtreeIds(folderId);
        var subfolderCount = Math.Max(0, subtreeIds.Count - 1);
        var linkCount = _allLinks.Count(l => subtreeIds.Contains(l.FolderId));
        if (ConfirmFolderDeleteAsync is not null &&
            !await ConfirmFolderDeleteAsync(
                _loc.Get("FolderDeleteConfirmTitle"),
                _loc.Format("FolderDeleteConfirmMessageFormat", folder.Path, subfolderCount, linkCount)))
        {
            return;
        }

        try
        {
            var result = await _services.Repository.DeleteFolderAsync(folderId);
            RemoveFoldersFromMemory(subtreeIds);
            // Reload instead of removing every link in memory: links shared with a virtual folder
            // stay active while only unshared links move to the trash.
            await ReloadLinksAsync();
            ShowToast(
                _loc.Format("ToastFolderDeletedFormat", folder.Name, result.LinksDeleted),
                actionText: _loc.Get("ToastUndo"),
                action: async () =>
                {
                    try
                    {
                        var restored = await _services.Repository.RestoreFolderAsync(folderId);
                        await ReloadLinksAsync();
                        ShowToast(_loc.Format("ToastUndoFolderRestoredFormat", restored.FoldersRestored, restored.LinksRestored));
                    }
                    catch (Exception ex)
                    {
                        ShowToast(FolderErrorMessage(ex), isError: true);
                    }
                });
        }
        catch (Exception ex)
        {
            await ReloadLinksAsync();
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private async Task ConvertFolderToVirtualAsync(string folderId)
    {
        var folder = _allFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        if (ConfirmConvertFolderAsync is not null &&
            !await ConfirmConvertFolderAsync(
                _loc.Get("FolderConvertConfirmTitle"),
                _loc.Format("FolderConvertConfirmMessageFormat", folder.Path)))
        {
            return;
        }

        try
        {
            var result = await _services.Repository.ConvertFolderToVirtualFolderAsync(folderId);
            await ReloadLinksAsync();
            ShowToast(_loc.Format("ToastFolderConvertedFormat", folder.Path, result.FoldersConverted, result.LinksLinked));
        }
        catch (Exception ex)
        {
            await ReloadLinksAsync();
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    /// <summary>Converts a tag from the sidebar (or tag manager) into a root virtual folder.</summary>
    public async Task ConvertTagToVirtualFolderAsync(string tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName))
            return;
        if (ConfirmConvertFolderAsync is not null &&
            !await ConfirmConvertFolderAsync(
                _loc.Get("TagManagerConvertConfirmTitle"),
                _loc.Format("TagManagerConvertConfirmMessageFormat", tagName)))
        {
            return;
        }

        try
        {
            var result = await _services.Repository.ConvertTagToVirtualFolderAsync(tagName);
            if (string.Equals(_tagFilter, tagName, StringComparison.OrdinalIgnoreCase))
                NavigateToLocation(new NavigationLocation("all", null, null, null), rebuild: false);
            await ReloadLinksAsync();
            ShowToast(_loc.Format("TagManagerConvertedFormat", tagName, result.LinksLinked));
        }
        catch (Exception ex)
        {
            await ReloadLinksAsync();
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private void ToggleVirtualFolder(string key)
    {
        var nextVirtual = string.Equals(_virtualFolderFilter, key, StringComparison.Ordinal) ? null : key;
        NavigateToLocation(new NavigationLocation("all", null, nextVirtual, null));
    }

    private void ToggleVirtualFolderExpanded(string key)
    {
        if (!_collapsedVirtualFolderIds.Add(key))
            _collapsedVirtualFolderIds.Remove(key);
        PersistCollapsedFolders();
        RefreshVirtualFolderOptions();
    }

    private void OpenVirtualFolderFromMain(string folderId)
    {
        if (_allVirtualFolders.All(f => !string.Equals(f.Id, folderId, StringComparison.Ordinal)))
            return;
        NavigateToLocation(new NavigationLocation("all", null, folderId, null));
    }

    private async Task ToggleVirtualFolderIncludeInTotalsAsync(string folderId)
    {
        var folder = _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        var include = !folder.IncludeInTotalsAndAnalysis;
        var subtreeIds = GetVirtualFolderSubtreeIds(folderId);
        try
        {
            await _services.Repository.SetVirtualFolderIncludeInTotalsAsync(folderId, include);
            foreach (var item in _allVirtualFolders.Where(f => subtreeIds.Contains(f.Id)))
                item.IncludeInTotalsAndAnalysis = include;
            RefreshVirtualFolderOptions();
            RefreshTagOptions();
            RebuildView();
            ShowToast(_loc.Get(include
                ? "ToastVirtualFolderIncludedInTotals"
                : "ToastVirtualFolderExcludedFromTotals"));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    [RelayCommand]
    private Task CreateRootVirtualFolderAsync() => CreateVirtualFolderCoreAsync(null, string.Empty);

    private Task CreateVirtualSubfolderAsync(string folderId)
    {
        var parent = _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        return CreateVirtualFolderCoreAsync(folderId, parent?.Path ?? string.Empty);
    }

    private async Task CreateVirtualFolderCoreAsync(string? parentId, string contextPath)
    {
        if (RequestFolderName is null)
            return;
        var name = await RequestFolderName(null, contextPath);
        if (string.IsNullOrWhiteSpace(name))
            return;

        try
        {
            var created = await _services.Repository.AddVirtualFolderAsync(parentId, name.Trim());
            if (_allVirtualFolders.All(f => !string.Equals(f.Id, created.Id, StringComparison.Ordinal)))
                _allVirtualFolders.Add(created);
            if (!string.IsNullOrEmpty(parentId) && _collapsedVirtualFolderIds.Remove(parentId))
                PersistCollapsedFolders();
            RefreshVirtualFolderOptions();
            NotifyFilterFlags();
            RebuildView();
            ShowToast(_loc.Get("ToastVirtualFolderCreated"));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private async Task RenameVirtualFolderAsync(string folderId)
    {
        if (RequestFolderName is null)
            return;
        var folder = _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        var name = await RequestFolderName(folder.Name, folder.Path);
        if (name is null)
            return;
        name = name.Trim();
        if (name.Length == 0 || string.Equals(name, folder.Name, StringComparison.Ordinal))
            return;

        try
        {
            await _services.Repository.RenameVirtualFolderAsync(folderId, name);
            await ReloadLinksAsync();
            ShowToast(_loc.Get("ToastVirtualFolderRenamed"));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private async Task MoveVirtualFolderAsync(string folderId)
    {
        if (RequestVirtualFolderMoveTarget is null)
            return;
        var folder = _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        var targetId = await RequestVirtualFolderMoveTarget(folder.Id, folder.Name, folder.Path);
        if (targetId is null || string.Equals(targetId, folder.ParentId, StringComparison.Ordinal))
            return;

        try
        {
            await _services.Repository.MoveVirtualFolderAsync(folderId, targetId);
            if (!string.IsNullOrEmpty(targetId) && _collapsedVirtualFolderIds.Remove(targetId))
                PersistCollapsedFolders();
            await ReloadLinksAsync();
            ShowToast(_loc.Get("ToastVirtualFolderMoved"));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private async Task DeleteVirtualFolderAsync(string folderId)
    {
        var folder = _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
        if (folder is null)
            return;
        var subtreeIds = GetVirtualFolderSubtreeIds(folderId);
        var subfolderCount = Math.Max(0, subtreeIds.Count - 1);
        var linkCount = _allLinks.Count(l => l.VirtualFolderIds.Any(subtreeIds.Contains));
        if (ConfirmFolderDeleteAsync is not null &&
            !await ConfirmFolderDeleteAsync(
                _loc.Get("VirtualFolderDeleteConfirmTitle"),
                _loc.Format("VirtualFolderDeleteConfirmMessageFormat", folder.Path, subfolderCount, linkCount)))
        {
            return;
        }

        try
        {
            var result = await _services.Repository.DeleteVirtualFolderAsync(folderId);
            if (_virtualFolderFilter is not null && subtreeIds.Contains(_virtualFolderFilter))
                _virtualFolderFilter = null;
            await ReloadLinksAsync();
            ShowToast(_loc.Format("ToastVirtualFolderDeletedFormat", folder.Name, result.LinksDeleted));
        }
        catch (Exception ex)
        {
            await ReloadLinksAsync();
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    [RelayCommand]
    private async Task AddCheckedToVirtualFolderAsync()
    {
        var ids = _checkedIds.ToList();
        if (ids.Count == 0 || RequestAddToVirtualFolder is null)
            return;
        var targetId = await RequestAddToVirtualFolder(ids.Count);
        if (string.IsNullOrWhiteSpace(targetId))
            return;
        await AddLinksToVirtualFolderCoreAsync(ids, targetId);
    }

    [RelayCommand]
    private async Task AddSelectedToVirtualFolderAsync()
    {
        if (SelectedLink is null || RequestAddToVirtualFolder is null)
            return;
        var targetId = await RequestAddToVirtualFolder(1);
        if (string.IsNullOrWhiteSpace(targetId))
            return;
        await AddLinksToVirtualFolderCoreAsync([SelectedLink.Id], targetId);
    }

    [RelayCommand]
    public async Task QuickAddToVirtualFolderAsync(string? folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId) ||
            !_allVirtualFolders.Any(f => string.Equals(f.Id, folderId, StringComparison.Ordinal)))
        {
            return;
        }

        var ids = GetQuickMoveLinkIds();
        if (ids.Count == 0)
        {
            ShowToast(_loc.Get("ToastSelectLinkFirst"), isError: true);
            return;
        }
        await AddLinksToVirtualFolderCoreAsync(ids, folderId);
    }

    public async Task AddLinksToVirtualFolderAsync(IReadOnlyList<string> ids, string folderId)
    {
        var validIds = ids
            .Distinct(StringComparer.Ordinal)
            .Where(id => _allLinks.Any(l => string.Equals(l.Id, id, StringComparison.Ordinal)))
            .ToList();
        if (validIds.Count == 0)
            return;
        await AddLinksToVirtualFolderCoreAsync(validIds, folderId);
    }

    private async Task AddLinksToVirtualFolderCoreAsync(IReadOnlyList<string> ids, string folderId)
    {
        try
        {
            var added = await _services.Repository.AddLinksToVirtualFolderAsync(folderId, ids);
            var selectedId = SelectedLink?.Id;
            await ReloadLinksAsync(selectedId);
            var folder = _allVirtualFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));
            ShowToast(_loc.Format("ToastLinksAddedToVirtualFolderFormat", added, folder?.Path ?? string.Empty));
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private string FolderErrorMessage(Exception ex) => ex.Message switch
    {
        "DUPLICATE_FOLDER" => _loc.Get("FolderDuplicateError"),
        "CANNOT_MOVE_INTO_SELF" => _loc.Get("FolderMoveInvalidError"),
        "FOLDER_NOT_FOUND" => _loc.Get("FolderNotFoundError"),
        "VIRTUAL_FOLDER_NOT_FOUND" => _loc.Get("VirtualFolderNotFoundError"),
        "DUPLICATE_VIRTUAL_FOLDER" => _loc.Get("VirtualFolderDuplicateError"),
        "TAG_NOT_FOUND" => _loc.Get("TagManagerSelectRequired"),
        _ => ex.Message,
    };

    private Dictionary<string, List<FolderRecord>> GetFolderChildren()
        => _allFolders
            .GroupBy(f => f.ParentId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(f => f.SortOrder)
                    .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList(),
                StringComparer.Ordinal);

    private HashSet<string> GetFolderSubtreeIds(string folderId)
    {
        var childrenByParent = GetFolderChildren();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(folderId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!ids.Add(current))
                continue;
            if (childrenByParent.TryGetValue(current, out var children))
            {
                foreach (var child in children)
                    pending.Push(child.Id);
            }
        }

        return ids;
    }

    private void ToggleTag(string key)
    {
        var nextTag = string.Equals(_tagFilter, key, StringComparison.OrdinalIgnoreCase) ? null : key;
        NavigateToLocation(new NavigationLocation("all", null, null, nextTag));
    }

    [RelayCommand]
    private void SetFilter(string kind)
    {
        if (kind is not ("all" or "pending" or "favorites" or "github" or "broken" or "archived"))
            return;
        NavigateToLocation(new NavigationLocation(kind, null, null, null));
    }

    [RelayCommand]
    private void ClearExtraFilters()
    {
        if (!HasAnyExtraFilters)
            return;
        ResetDetailFilterSelections();
        var target = new NavigationLocation(_filterKind, null, null, null);
        if (!NavigateToLocation(target))
        {
            UpdateSidebarSelectionFlags();
            RebuildView(resetScroll: true);
        }
    }

    [RelayCommand]
    private void ClearAllFilters()
    {
        _suppressViewRefresh = true;
        SearchQuery = string.Empty;
        _suppressViewRefresh = false;
        ResetDetailFilterSelections();
        var target = new NavigationLocation("all", null, null, null);
        if (!NavigateToLocation(target))
        {
            UpdateSidebarSelectionFlags();
            RebuildView(resetScroll: true);
        }
    }

    private static string BuildHaystack(LinkRecord link)
    {
        var tags = link.Tags.Count > 0 ? string.Join(' ', link.Tags) : string.Empty;
        return string.Join('\n',
            link.DisplayTitle, link.Url, link.Summary, link.Description, link.Category,
            link.FolderPath, string.Join(' ', link.VirtualFolderPaths), link.Domain, tags, link.SourceBrowser,
            link.GitHubOwner, link.GitHubRepo, link.GitHubDescription, link.GitHubLanguage,
            string.Join(' ', link.GitHubLanguages.Select(l => l.Name)),
            string.Join(' ', link.GitHubTopics));
    }

    private bool HasActiveLinkFilters()
        => !string.IsNullOrWhiteSpace(SearchQuery)
           || _categoryFilter is not null
           || _domainFilter is not null
           || _statusFilter is not null
           || _onlyGitHubEnriched
           || _advancedIncludeFolderIds.Count > 0
           || _advancedExcludeFolderIds.Count > 0;

    private NavigationLocation CaptureNavigationLocation()
        => new(_filterKind, _folderFilter, _virtualFolderFilter, _tagFilter);

    private NavigationLocation SanitizeNavigationLocation(NavigationLocation location)
    {
        var kind = location.FilterKind is "all" or "pending" or "favorites" or "github" or "broken" or "archived"
            ? location.FilterKind
            : "all";
        var folderId = location.FolderId is not null &&
                       _allFolders.Any(f => string.Equals(f.Id, location.FolderId, StringComparison.Ordinal))
            ? location.FolderId
            : null;
        var virtualFolderId = location.VirtualFolderId is not null &&
                              _allVirtualFolders.Any(f => string.Equals(f.Id, location.VirtualFolderId, StringComparison.Ordinal))
            ? location.VirtualFolderId
            : null;
        var tag = location.Tag is not null &&
                  _allLinks.Any(l => l.Tags.Any(t => string.Equals(t, location.Tag, StringComparison.OrdinalIgnoreCase)))
            ? location.Tag
            : null;
        if (folderId is not null)
            return new NavigationLocation("all", folderId, null, null);
        if (virtualFolderId is not null)
            return new NavigationLocation("all", null, virtualFolderId, null);
        if (tag is not null)
            return new NavigationLocation("all", null, null, tag);
        return new NavigationLocation(kind, null, null, null);
    }

    private void ApplyNavigationFields(NavigationLocation location)
    {
        _filterKind = location.FilterKind is "all" or "pending" or "favorites" or "github" or "broken" or "archived"
            ? location.FilterKind
            : "all";
        _folderFilter = location.FolderId;
        _virtualFolderFilter = location.VirtualFolderId;
        _tagFilter = location.Tag;
        UpdateSidebarSelectionFlags();
    }

    private bool NavigateToLocation(NavigationLocation target, bool rebuild = true, bool resetScroll = true)
    {
        if (_isApplyingHistory)
            return false;
        var current = CaptureNavigationLocation();
        if (current == target)
            return false;
        _backHistory.Add(current);
        _forwardHistory.Clear();
        ApplyNavigationFields(target);
        if (rebuild)
            RebuildView(resetScroll);
        NotifyNavigationState();
        return true;
    }

    private void NotifyNavigationState()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    private void PruneNavigationHistory()
    {
        var folderIds = _allFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var virtualFolderIds = _allVirtualFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var changed = _backHistory.RemoveAll(l =>
            (l.FolderId is not null && !folderIds.Contains(l.FolderId)) ||
            (l.VirtualFolderId is not null && !virtualFolderIds.Contains(l.VirtualFolderId))) > 0;
        changed |= _forwardHistory.RemoveAll(l =>
            (l.FolderId is not null && !folderIds.Contains(l.FolderId)) ||
            (l.VirtualFolderId is not null && !virtualFolderIds.Contains(l.VirtualFolderId))) > 0;
        if (changed)
            NotifyNavigationState();
    }

    [RelayCommand]
    private void NavigateBack()
    {
        while (_backHistory.Count > 0)
        {
            var target = _backHistory[^1];
            _backHistory.RemoveAt(_backHistory.Count - 1);
            target = SanitizeNavigationLocation(target);
            var current = CaptureNavigationLocation();
            if (target == current)
                continue;
            _forwardHistory.Add(current);
            _isApplyingHistory = true;
            try
            {
                ApplyNavigationFields(target);
                RebuildView(resetScroll: true);
            }
            finally
            {
                _isApplyingHistory = false;
            }
            NotifyNavigationState();
            return;
        }
        NotifyNavigationState();
    }

    [RelayCommand]
    private void NavigateForward()
    {
        while (_forwardHistory.Count > 0)
        {
            var target = _forwardHistory[^1];
            _forwardHistory.RemoveAt(_forwardHistory.Count - 1);
            target = SanitizeNavigationLocation(target);
            var current = CaptureNavigationLocation();
            if (target == current)
                continue;
            _backHistory.Add(current);
            _isApplyingHistory = true;
            try
            {
                ApplyNavigationFields(target);
                RebuildView(resetScroll: true);
            }
            finally
            {
                _isApplyingHistory = false;
            }
            NotifyNavigationState();
            return;
        }
        NotifyNavigationState();
    }

    private static Dictionary<string, string> BuildChildFolderMap<T>(
        IReadOnlyList<T> immediateChildren,
        Func<T, string> idOf,
        Func<string, IReadOnlyList<T>?> childrenOf)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var child in immediateChildren)
        {
            var childId = idOf(child);
            var pending = new Stack<string>();
            pending.Push(childId);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!map.TryAdd(current, childId))
                    continue;
                var nested = childrenOf(current);
                if (nested is null)
                    continue;
                foreach (var grandchild in nested)
                    pending.Push(idOf(grandchild));
            }
        }
        return map;
    }

    private void RefreshSubfolders(IReadOnlyList<LinkRecord> filtered)
    {
        var rows = new List<MainFolderCardViewModel>();
        var hideEmpty = HasActiveLinkFilters();
        if (_folderFilter is not null)
        {
            var childrenByParent = GetFolderChildren();
            if (childrenByParent.TryGetValue(_folderFilter, out var children) && children.Count > 0)
            {
                var childOf = BuildChildFolderMap(
                    children,
                    child => child.Id,
                    id => childrenByParent.TryGetValue(id, out var nested) ? nested : null);
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var link in filtered)
                {
                    if (!string.IsNullOrEmpty(link.FolderId) && childOf.TryGetValue(link.FolderId, out var childId))
                        counts[childId] = counts.GetValueOrDefault(childId) + 1;
                }
                foreach (var child in children)
                {
                    var count = counts.GetValueOrDefault(child.Id);
                    if (hideEmpty && count == 0)
                        continue;
                    rows.Add(new MainFolderCardViewModel(
                        child.Id,
                        child.Name,
                        child.Path,
                        count,
                        _loc.Format("MainFolderCardCountFormat", count),
                        isVirtual: false,
                        badgeText: string.Empty,
                        () => OpenFolderFromMain(child.Id)));
                }
            }
        }
        else if (_virtualFolderFilter is not null)
        {
            var childrenByParent = GetVirtualFolderChildren();
            if (childrenByParent.TryGetValue(_virtualFolderFilter, out var children) && children.Count > 0)
            {
                var childOf = BuildChildFolderMap(
                    children,
                    child => child.Id,
                    id => childrenByParent.TryGetValue(id, out var nested) ? nested : null);
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var link in filtered)
                {
                    foreach (var folderId in link.VirtualFolderIds.Distinct(StringComparer.Ordinal))
                    {
                        if (!childOf.TryGetValue(folderId, out var childId))
                            continue;
                        counts[childId] = counts.GetValueOrDefault(childId) + 1;
                        break;
                    }
                }
                var badge = _loc.Get("VirtualFolderBadge");
                foreach (var child in children)
                {
                    var count = counts.GetValueOrDefault(child.Id);
                    if (hideEmpty && count == 0)
                        continue;
                    rows.Add(new MainFolderCardViewModel(
                        child.Id,
                        child.Name,
                        child.Path,
                        count,
                        _loc.Format("MainFolderCardCountFormat", count),
                        isVirtual: true,
                        badgeText: badge,
                        () => OpenVirtualFolderFromMain(child.Id)));
                }
            }
        }

        if (rows.Count == 0 && Subfolders.Count == 0)
            return;
        Subfolders.ReplaceAll(rows);
        OnPropertyChanged(nameof(HasSubfolders));
        OnPropertyChanged(nameof(ShowSubfoldersPanel));
        OnPropertyChanged(nameof(SubfoldersToggleText));
        OnPropertyChanged(nameof(SubfoldersHeaderText));
    }

    private void RebuildView(bool resetScroll = false)
    {
        if (_suppressViewRefresh)
            return;

        var idToKeep = _currentLinkId;
        IEnumerable<LinkRecord> query = _allLinks;

        query = _filterKind switch
        {
            "pending" => query.Where(l => !l.IsArchived && l.AnalysisStatus is AnalysisStatus.New or AnalysisStatus.Failed),
            "favorites" => query.Where(l => !l.IsArchived && l.IsFavorite),
            "github" => query.Where(l => !l.IsArchived && l.IsGitHub),
            "broken" => query.Where(l => !l.IsArchived && l.LinkHealth == LinkHealthStatus.Broken),
            "archived" => query.Where(l => l.IsArchived),
            _ => query.Where(l => !l.IsArchived),
        };
        // Virtual folder views show every member of that folder; all other views default to the
        // main library scope (virtual-only links require their virtual folder to opt in).
        if (_virtualFolderFilter is null && _filterKind != "archived")
            query = query.Where(IsIncludedInLibrary);

        query = ApplyAdvancedFolderFilter(query);

        if (_folderFilter is not null)
        {
            var folderIds = GetFolderSubtreeIds(_folderFilter);
            query = query.Where(l => folderIds.Contains(l.FolderId));
        }
        if (_virtualFolderFilter is not null)
        {
            var virtualFolderIds = GetVirtualFolderSubtreeIds(_virtualFolderFilter);
            query = query.Where(l => l.VirtualFolderIds.Any(virtualFolderIds.Contains));
        }
        if (_tagFilter is not null)
            query = query.Where(l => l.Tags.Any(t => string.Equals(t, _tagFilter, StringComparison.OrdinalIgnoreCase)));
        if (_categoryFilter is not null)
        {
            query = query.Where(l => string.Equals((l.Category ?? string.Empty).Trim(), _categoryFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (_domainFilter is not null)
        {
            query = query.Where(l => string.Equals((l.Domain ?? string.Empty).Trim(), _domainFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (_statusFilter is not null)
        {
            query = _statusFilter switch
            {
                "new" => query.Where(l => l.AnalysisStatus == AnalysisStatus.New),
                "done" => query.Where(l => l.AnalysisStatus == AnalysisStatus.Done),
                "failed" => query.Where(l => l.AnalysisStatus == AnalysisStatus.Failed),
                _ => query,
            };
        }
        if (_onlyGitHubEnriched)
            query = query.Where(l => l.GitHubSyncedAtUtc is not null);

        var term = SearchQuery.Trim();
        if (term.Length > 0)
            query = query.Where(l => BuildHaystack(l).Contains(term, StringComparison.OrdinalIgnoreCase));

        query = SelectedSort?.Key switch
        {
            "original" => query.OrderBy(l => l.SortOrder)
                               .ThenBy(l => l.ImportedAtUtc),
            "manual" => query.OrderBy(l => l.ManualOrder ?? l.SortOrder)
                             .ThenBy(l => l.SortOrder)
                             .ThenBy(l => l.ImportedAtUtc),
            "title" => query.OrderBy(l => l.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                             .ThenByDescending(l => l.ImportedAtUtc),
            "stars" => query.OrderByDescending(l => l.GitHubStars)
                            .ThenByDescending(l => l.ImportedAtUtc),
            _ => query.OrderByDescending(l => l.ImportedAtUtc)
                      .ThenBy(l => l.SortOrder)
                      .ThenByDescending(l => l.CreatedAtUtc),
        };

        var filtered = query.ToList();
        RefreshSubfolders(filtered);
        var useBulkReplace = resetScroll || Math.Abs(Links.Count - filtered.Count) > 80;
        if (!resetScroll)
            ListRebuildStarting?.Invoke();
        _suppressViewRefresh = true;
        var previousSelected = SelectedLink;
        var previousSelectedIndex = previousSelected is null ? -1 : Links.IndexOf(previousSelected);
        var selectedUpdated = false;

        if (useBulkReplace)
        {
            // Bulk replace raises one Reset notification instead of thousands of per-item changes.
            var existingById = new Dictionary<string, LinkItemViewModel>(StringComparer.Ordinal);
            foreach (var item in Links)
                existingById[item.Id] = item;

            var nextItems = new List<LinkItemViewModel>(filtered.Count);
            foreach (var record in filtered)
            {
                if (existingById.TryGetValue(record.Id, out var existing))
                {
                    if (SyncLinkItem(existing, record) && string.Equals(record.Id, idToKeep, StringComparison.Ordinal))
                        selectedUpdated = true;
                    nextItems.Add(existing);
                }
                else
                {
                    nextItems.Add(new LinkItemViewModel(record, _loc, OnItemCheckedChanged, ToggleFavoriteAsync)
                    {
                        IsChecked = _checkedIds.Contains(record.Id),
                    });
                }
            }
            Links.ReplaceAll(nextItems);
        }
        else
        {
            // Synchronise the collection in place so the ScrollViewer keeps its offset and cards do
            // not get recreated on analysis progress, archiving or favorite changes.
            var desiredIds = filtered.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            for (var i = Links.Count - 1; i >= 0; i--)
            {
                if (!desiredIds.Contains(Links[i].Id))
                    Links.RemoveAt(i);
            }

            for (var i = 0; i < filtered.Count; i++)
            {
                var record = filtered[i];
                if (i < Links.Count && string.Equals(Links[i].Id, record.Id, StringComparison.Ordinal))
                {
                    if (SyncLinkItem(Links[i], record) && string.Equals(record.Id, idToKeep, StringComparison.Ordinal))
                        selectedUpdated = true;
                    continue;
                }

                var existingIndex = -1;
                for (var j = i + 1; j < Links.Count; j++)
                {
                    if (string.Equals(Links[j].Id, record.Id, StringComparison.Ordinal))
                    {
                        existingIndex = j;
                        break;
                    }
                }

                if (existingIndex >= 0)
                {
                    var existing = Links[existingIndex];
                    Links.Move(existingIndex, i);
                    if (SyncLinkItem(existing, record) && string.Equals(record.Id, idToKeep, StringComparison.Ordinal))
                        selectedUpdated = true;
                }
                else
                {
                    var item = new LinkItemViewModel(record, _loc, OnItemCheckedChanged, ToggleFavoriteAsync)
                    {
                        IsChecked = _checkedIds.Contains(record.Id),
                    };
                    Links.Insert(i, item);
                }
            }

            while (Links.Count > filtered.Count)
                Links.RemoveAt(Links.Count - 1);
        }

        LinkItemViewModel? toSelect = null;
        if (idToKeep is not null)
            toSelect = Links.FirstOrDefault(l => string.Equals(l.Id, idToKeep, StringComparison.Ordinal));
        if (toSelect is null && Links.Count > 0)
        {
            toSelect = !resetScroll && previousSelectedIndex >= 0
                ? Links[Math.Clamp(previousSelectedIndex, 0, Links.Count - 1)]
                : Links[0];
        }

        var selectionChanged = !ReferenceEquals(previousSelected, toSelect);
        var willTriggerSelectionChanged = !ReferenceEquals(SelectedLink, toSelect);
        _suppressViewRefresh = false;
        _currentLinkId = toSelect?.Id;
        SelectedLink = toSelect;

        foreach (var item in Links)
            item.IsCurrent = ReferenceEquals(item, toSelect);

        if (toSelect is not null && !willTriggerSelectionChanged && (selectionChanged || selectedUpdated))
            _ = LoadHistoryAsync(toSelect);

        NotifySelectedChanged();
        NotifyComputedState();
        if (resetScroll)
            ListResetRequested?.Invoke();
        else
            ListRebuildCompleted?.Invoke();
    }

    private bool SyncLinkItem(LinkItemViewModel item, LinkRecord record)
    {
        var updated = item.UpdateModel(record);
        var isChecked = _checkedIds.Contains(record.Id);
        if (item.IsChecked != isChecked)
            item.IsChecked = isChecked;
        return updated;
    }

    // ---------------------------------------------------------------------
    // Selection checkboxes & favorites
    // ---------------------------------------------------------------------

    private void OnItemCheckedChanged(LinkItemViewModel item)
    {
        if (_suppressViewRefresh)
            return;

        if (item.IsChecked)
            _checkedIds.Add(item.Id);
        else
            _checkedIds.Remove(item.Id);

        SelectedCount = _checkedIds.Count;
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(AnalyzePrimaryLabel));
        OnPropertyChanged(nameof(PrimaryButtonEnabled));
    }

    [RelayCommand]
    private void DeselectAll()
    {
        if (_checkedIds.Count == 0)
            return;

        _suppressViewRefresh = true;
        foreach (var item in Links)
            item.IsChecked = false;
        _suppressViewRefresh = false;

        _checkedIds.Clear();
        SelectedCount = 0;
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(AnalyzePrimaryLabel));
        OnPropertyChanged(nameof(PrimaryButtonEnabled));
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        if (Links.Count == 0)
            return;
        SetVisibleChecked(_ => true);
    }

    [RelayCommand]
    private void InvertSelection()
    {
        if (Links.Count == 0)
            return;
        SetVisibleChecked(item => !item.IsChecked);
    }

    private void SetVisibleChecked(Func<LinkItemViewModel, bool> shouldCheck)
    {
        _suppressViewRefresh = true;
        foreach (var item in Links)
        {
            var target = shouldCheck(item);
            item.IsChecked = target;
            if (target)
                _checkedIds.Add(item.Id);
            else
                _checkedIds.Remove(item.Id);
        }
        _suppressViewRefresh = false;

        SelectedCount = _checkedIds.Count;
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(AnalyzePrimaryLabel));
        OnPropertyChanged(nameof(PrimaryButtonEnabled));
    }

    private static List<string> ParseTagInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        return TagNormalizer.Normalize(
            raw.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            maxTags: 24);
    }

    [RelayCommand]
    private async Task MoveCheckedAsync()
    {
        var ids = _checkedIds.ToList();
        if (ids.Count == 0 || RequestLinkMoveTarget is null)
            return;
        var targetId = await RequestLinkMoveTarget(ids.Count);
        if (targetId is null)
            return;

        await MoveLinksCoreAsync(ids, targetId);
    }

    [RelayCommand]
    private async Task MoveSelectedAsync()
    {
        if (SelectedLink is null || RequestLinkMoveTarget is null)
            return;
        var linkId = SelectedLink.Id;
        var targetId = await RequestLinkMoveTarget(1);
        if (targetId is null)
            return;

        await MoveLinksCoreAsync([linkId], targetId);
    }

    /// <summary>Moves the checked links, or the selected link when nothing is checked, straight into a sidebar folder.</summary>
    [RelayCommand]
    public async Task QuickMoveToFolderAsync(string? folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId) ||
            !_allFolders.Any(f => string.Equals(f.Id, folderId, StringComparison.Ordinal)))
        {
            return;
        }

        var ids = GetQuickMoveLinkIds();
        if (ids.Count == 0)
        {
            ShowToast(_loc.Get("ToastSelectLinkFirst"), isError: true);
            return;
        }

        await MoveLinksCoreAsync(ids, folderId);
    }

    private List<string> GetQuickMoveLinkIds()
    {
        var validIds = _allLinks.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var checkedValid = _checkedIds.Where(validIds.Contains).ToList();
        if (checkedValid.Count > 0)
            return checkedValid;
        return SelectedLink is { } selected && validIds.Contains(selected.Id) ? [selected.Id] : [];
    }

    /// <summary>Moves links to a folder (used by drag-and-drop onto sidebar folders).</summary>
    public async Task MoveLinksToFolderAsync(IReadOnlyList<string> ids, string folderId)
    {
        var validIds = ids
            .Distinct(StringComparer.Ordinal)
            .Where(id => _allLinks.Any(l => string.Equals(l.Id, id, StringComparison.Ordinal)))
            .ToList();
        if (validIds.Count == 0)
            return;
        await MoveLinksCoreAsync(validIds, folderId);
    }

    private async Task MoveLinksCoreAsync(IReadOnlyList<string> ids, string? targetId)
    {
        var idSet = ids.ToHashSet(StringComparer.Ordinal);
        var previousFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var link in _allLinks)
        {
            if (idSet.Contains(link.Id))
                previousFolders[link.Id] = link.FolderId;
        }

        try
        {
            var moved = await _services.Repository.MoveLinksAsync(ids, targetId);
            var normalizedTarget = targetId ?? string.Empty;
            var assignments = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in previousFolders.Keys)
                assignments[id] = normalizedTarget;
            ApplyFolderAssignmentsToMemory(assignments);
            var targetName = string.IsNullOrEmpty(targetId)
                ? _loc.Get("CleanupUnfiled")
                : _allFolders.FirstOrDefault(f => string.Equals(f.Id, targetId, StringComparison.Ordinal))?.Path
                  ?? _loc.Get("CleanupUnfiled");
            ShowToast(
                _loc.Format("ToastLinksMovedFormat", moved, targetName),
                actionText: _loc.Get("ToastUndo"),
                action: async () =>
                {
                    foreach (var group in previousFolders.GroupBy(pair => pair.Value, StringComparer.Ordinal))
                        await _services.Repository.MoveLinksAsync(group.Select(pair => pair.Key).ToList(), group.Key);
                    ApplyFolderAssignmentsToMemory(previousFolders);
                    ShowToast(_loc.Get("ToastMoveUndone"));
                });
        }
        catch (Exception ex)
        {
            ShowToast(FolderErrorMessage(ex), isError: true);
        }
    }

    private void RemoveLinksFromMemory(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
            return;
        var idSet = ids as HashSet<string> ?? ids.ToHashSet(StringComparer.Ordinal);
        if (idSet.Count == 0)
            return;
        _allLinks.RemoveAll(link => idSet.Contains(link.Id));
        foreach (var id in idSet)
        {
            _checkedIds.Remove(id);
            if (string.Equals(_currentLinkId, id, StringComparison.Ordinal))
                _currentLinkId = null;
        }
        SelectedCount = _checkedIds.Count;
    }

    private void RemoveFoldersFromMemory(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0)
            return;
        var idSet = ids as HashSet<string> ?? ids.ToHashSet(StringComparer.Ordinal);
        _allFolders.RemoveAll(folder => idSet.Contains(folder.Id));
        if (_collapsedFolderIds.RemoveWhere(idSet.Contains) > 0)
            PersistCollapsedFolders();
        _advancedIncludeFolderIds.RemoveWhere(idSet.Contains);
        _advancedExcludeFolderIds.RemoveWhere(idSet.Contains);
        if (_folderFilter is not null && idSet.Contains(_folderFilter))
            _folderFilter = null;
    }

    private void RefreshAfterCollectionMutation()
    {
        var validFolderIds = _allFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        if (_folderFilter is not null && !validFolderIds.Contains(_folderFilter))
            _folderFilter = null;
        _advancedIncludeFolderIds.RemoveWhere(id => !validFolderIds.Contains(id));
        _advancedExcludeFolderIds.RemoveWhere(id => !validFolderIds.Contains(id));
        var validVirtualFolderIds = _allVirtualFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        if (_virtualFolderFilter is not null && !validVirtualFolderIds.Contains(_virtualFolderFilter))
            _virtualFolderFilter = null;
        PruneCollapsedFolders();
        PruneNavigationHistory();

        if (_tagFilter is not null &&
            !_allLinks.Any(l => l.Tags.Any(t => string.Equals(t, _tagFilter, StringComparison.OrdinalIgnoreCase))))
        {
            _tagFilter = null;
        }

        var validLinkIds = _allLinks.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        _checkedIds.RemoveWhere(id => !validLinkIds.Contains(id));
        SelectedCount = _checkedIds.Count;

        RefreshFolderOptions();
        RefreshVirtualFolderOptions();
        RefreshTagOptions();
        RefreshDetailFilterOptions();
        NotifyFilterFlags();
        RebuildView();
    }

    private void RefreshAfterTagMutation()
    {
        if (_tagFilter is not null &&
            !_allLinks.Any(l => l.Tags.Any(t => string.Equals(t, _tagFilter, StringComparison.OrdinalIgnoreCase))))
        {
            _tagFilter = null;
        }
        RefreshTagOptions();
        NotifyFilterFlags();
        RebuildView();
    }

    private async Task RefreshFoldersAndLinkPathsAsync()
    {
        var folders = await _services.Repository.GetFoldersAsync();
        _allFolders.Clear();
        _allFolders.AddRange(folders);
        var validFolderIds = _allFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        PruneCollapsedFolders();
        PruneNavigationHistory();
        if (_folderFilter is not null && !validFolderIds.Contains(_folderFilter))
            _folderFilter = null;
        _advancedIncludeFolderIds.RemoveWhere(id => !validFolderIds.Contains(id));
        _advancedExcludeFolderIds.RemoveWhere(id => !validFolderIds.Contains(id));

        var pathById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in _allFolders)
            pathById[folder.Id] = folder.Path;

        for (var i = 0; i < _allLinks.Count; i++)
        {
            var link = _allLinks[i];
            var path = !string.IsNullOrEmpty(link.FolderId) && pathById.TryGetValue(link.FolderId, out var resolved)
                ? resolved
                : string.Empty;
            if (string.Equals(link.FolderPath, path, StringComparison.Ordinal))
                continue;
            var updated = link.Clone();
            updated.FolderPath = path;
            _allLinks[i] = updated;
        }

        RefreshFolderOptions();
        NotifyFilterFlags();
        RebuildView();
    }

    private void ApplyFolderAssignmentsToMemory(IReadOnlyDictionary<string, string> assignments)
    {
        if (assignments.Count == 0)
            return;

        var pathCache = new Dictionary<string, string>(StringComparer.Ordinal);
        string PathFor(string folderId)
        {
            if (string.IsNullOrEmpty(folderId))
                return string.Empty;
            if (pathCache.TryGetValue(folderId, out var cached))
                return cached;
            var path = _allFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal))?.Path
                       ?? string.Empty;
            pathCache[folderId] = path;
            return path;
        }

        for (var i = 0; i < _allLinks.Count; i++)
        {
            var link = _allLinks[i];
            if (!assignments.TryGetValue(link.Id, out var rawFolderId))
                continue;

            var folderId = rawFolderId ?? string.Empty;
            var folderPath = PathFor(folderId);
            if (string.Equals(link.FolderId, folderId, StringComparison.Ordinal) &&
                string.Equals(link.FolderPath, folderPath, StringComparison.Ordinal))
            {
                continue;
            }

            var updated = link.Clone();
            updated.FolderId = folderId;
            updated.FolderPath = folderPath;
            _allLinks[i] = updated;
        }

        UpdateFolderCounts();
        RebuildView();
    }

    [RelayCommand]
    private Task AddTagsCheckedAsync() => AddTagsCoreAsync(_checkedIds.ToList(), single: false);

    [RelayCommand]
    private Task AddTagsSelectedAsync()
        => SelectedLink is null ? Task.CompletedTask : AddTagsCoreAsync([SelectedLink.Id], single: true);

    private async Task AddTagsCoreAsync(IReadOnlyList<string> ids, bool single)
    {
        if (ids.Count == 0 || RequestTextInput is null)
            return;
        var input = await RequestTextInput(
            _loc.Get(single ? "SingleAddTagsTitle" : "BatchAddTagsTitle"),
            _loc.Format("BatchAddTagsSubtitleFormat", ids.Count),
            _loc.Get("FieldTagsPlaceholder"),
            _loc.Get("BatchApplyAction"));
        var tags = ParseTagInput(input);
        if (tags.Count == 0)
            return;

        try
        {
            var affected = await _services.Repository.AddTagsToLinksAsync(ids, tags);
            if (affected > 0)
            {
                var normalized = TagNormalizer.Normalize(tags, maxTags: 24);
                var idSet = ids.ToHashSet(StringComparer.Ordinal);
                for (var i = 0; i < _allLinks.Count; i++)
                {
                    var link = _allLinks[i];
                    if (!idSet.Contains(link.Id))
                        continue;
                    if (normalized.All(tag => link.Tags.Any(existing => string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase))))
                        continue;
                    var merged = new List<string>(link.Tags);
                    foreach (var tag in normalized)
                    {
                        if (merged.All(existing => !string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase)))
                            merged.Add(tag);
                    }
                    var updated = link.Clone();
                    updated.Tags = merged;
                    _allLinks[i] = updated;
                }
                RefreshAfterTagMutation();
            }
            ShowToast(_loc.Format("ToastTagsAddedFormat", affected, string.Join("  ", tags)));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private Task RemoveTagsCheckedAsync() => RemoveTagsCoreAsync(_checkedIds.ToList(), single: false);

    [RelayCommand]
    private Task RemoveTagsSelectedAsync()
        => SelectedLink is null ? Task.CompletedTask : RemoveTagsCoreAsync([SelectedLink.Id], single: true);

    private async Task RemoveTagsCoreAsync(IReadOnlyList<string> ids, bool single)
    {
        if (ids.Count == 0 || RequestTextInput is null)
            return;
        var input = await RequestTextInput(
            _loc.Get(single ? "SingleRemoveTagsTitle" : "BatchRemoveTagsTitle"),
            _loc.Format("BatchRemoveTagsSubtitleFormat", ids.Count),
            _loc.Get("BatchRemoveTagsPlaceholder"),
            _loc.Get("BatchApplyAction"));
        var tags = ParseTagInput(input);
        if (tags.Count == 0)
            return;

        try
        {
            var affected = await _services.Repository.RemoveTagsFromLinksAsync(ids, tags);
            if (affected > 0)
            {
                var normalized = TagNormalizer.Normalize(tags, maxTags: 24);
                var removeSet = normalized.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var idSet = ids.ToHashSet(StringComparer.Ordinal);
                for (var i = 0; i < _allLinks.Count; i++)
                {
                    var link = _allLinks[i];
                    if (!idSet.Contains(link.Id))
                        continue;
                    if (!link.Tags.Any(tag => removeSet.Contains(tag)))
                        continue;
                    var remaining = link.Tags.Where(tag => !removeSet.Contains(tag)).ToList();
                    var updated = link.Clone();
                    updated.Tags = remaining;
                    _allLinks[i] = updated;
                }
                RefreshAfterTagMutation();
            }
            ShowToast(_loc.Format("ToastTagsRemovedFormat", affected, string.Join("  ", tags)));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private Task ToggleFavoriteSelectedAsync()
        => SelectedLink is null ? Task.CompletedTask : ToggleFavoriteAsync(SelectedLink);

    private async Task ToggleFavoriteAsync(LinkItemViewModel item)
    {
        var newValue = !item.Model.IsFavorite;
        try
        {
            await _services.Repository.SetFavoriteAsync(item.Id, newValue);
            var index = _allLinks.FindIndex(l => string.Equals(l.Id, item.Id, StringComparison.Ordinal));
            if (index >= 0)
            {
                var updated = _allLinks[index].Clone();
                updated.IsFavorite = newValue;
                _allLinks[index] = updated;
            }
            _currentLinkId = item.Id;
            RebuildView();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    // ---------------------------------------------------------------------
    // Data loading, imports & deletion
    // ---------------------------------------------------------------------

    public async Task ReloadLinksAsync(string? selectId = null)
    {
        var links = await _services.Repository.GetLinksAsync();
        var folders = await _services.Repository.GetFoldersAsync();
        var virtualFolders = await _services.Repository.GetVirtualFoldersAsync();
        _allLinks.Clear();
        _allLinks.AddRange(links);
        _allFolders.Clear();
        _allFolders.AddRange(folders);
        _allVirtualFolders.Clear();
        _allVirtualFolders.AddRange(virtualFolders);
        if (_folderFilter is not null &&
            !_allFolders.Any(f => string.Equals(f.Id, _folderFilter, StringComparison.Ordinal)))
        {
            _folderFilter = null;
        }
        var validFolderIds = _allFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        if (_virtualFolderFilter is not null &&
            !_allVirtualFolders.Any(f => string.Equals(f.Id, _virtualFolderFilter, StringComparison.Ordinal)))
        {
            _virtualFolderFilter = null;
        }
        var validVirtualFolderIds = _allVirtualFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        PruneCollapsedFolders();
        PruneNavigationHistory();
        if (_tagFilter is not null &&
            !_allLinks.Any(l => l.Tags.Any(t => string.Equals(t, _tagFilter, StringComparison.OrdinalIgnoreCase))))
        {
            _tagFilter = null;
        }

        var validIds = _allLinks.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        _checkedIds.RemoveWhere(id => !validIds.Contains(id));
        SelectedCount = _checkedIds.Count;

        if (selectId is not null)
            _currentLinkId = selectId;

        RefreshFilterOptions();
        RefreshDetailFilterOptions();
        RebuildView();
    }

    /// <summary>Clears active filters and focuses a specific link (used after adding or editing).</summary>
    public async Task ShowLinkAsync(string linkId)
    {
        _suppressViewRefresh = true;
        SearchQuery = string.Empty;
        _suppressViewRefresh = false;
        ResetDetailFilterSelections();
        NavigateToLocation(new NavigationLocation("all", null, null, null), rebuild: false);
        _currentLinkId = linkId;
        UpdateSidebarSelectionFlags();
        await ReloadLinksAsync(linkId);
    }

    public async Task ImportFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return;

        var parsedFiles = new List<(string Path, BookmarkParseResult Parsed)>();
        var errors = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                var parsed = await BookmarkParser.ParseFileAsync(path);
                if (parsed.Entries.Count == 0 && parsed.Folders.Count == 0)
                    errors.Add($"{Path.GetFileName(path)}: {_loc.Get("ToastImportEmpty")}");
                else
                    parsedFiles.Add((path, parsed));
            }
            catch (Exception ex) when (ex is BookmarkFormatException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        if (parsedFiles.Count > 0)
            await TryCreateSafetySnapshotAsync(_loc.Get("SnapshotLabelBeforeImport"), "auto-import");

        var existingIds = _allLinks.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var added = 0;
        var skipped = 0;
        var foldersAdded = 0;
        var recognized = new List<ImportResult>();
        try
        {
            foreach (var (path, parsed) in parsedFiles)
            {
                var source = new ImportSourceDescriptor
                {
                    Browser = parsed.Browser,
                    FileName = Path.GetFileName(path),
                    FilePath = path,
                    Format = parsed.Format,
                };
                var result = await _services.Repository.ImportFileAsync(parsed.Entries, parsed.Folders, source);
                added += result.Added;
                skipped += result.Skipped;
                foldersAdded += result.FoldersAdded;
                if (result.IsRecognizedSource)
                    recognized.Add(result);
            }
        }
        catch (Exception ex)
        {
            ShowToast(_loc.Format("ToastImportFailed", ex.Message), isError: true);
            return;
        }

        await ReloadLinksAsync();
        var focusLinkId = added > 0 && _services.Settings.FocusImportedLink
            ? _allLinks
                .Where(l => !existingIds.Contains(l.Id))
                .OrderByDescending(l => l.ImportedAtUtc)
                .ThenByDescending(l => l.CreatedAtUtc)
                .Select(l => l.Id)
                .FirstOrDefault()
            : null;
        if (recognized.Count > 0)
        {
            var first = recognized[0];
            var diffAdded = recognized.Sum(r => r.Diff?.Added.Count ?? 0);
            var diffRemoved = recognized.Sum(r => r.Diff?.Removed.Count ?? 0);
            var diffMoved = recognized.Sum(r => r.Diff?.Moved.Count ?? 0);
            var diffRenamed = recognized.Sum(r => r.Diff?.Renamed.Count ?? 0);
            ShowToast(_loc.Format(
                "ToastTrackedImportFormat",
                first.SourceName,
                diffAdded,
                diffRemoved,
                diffMoved,
                diffRenamed,
                added,
                skipped));
        }
        else if (added > 0 && foldersAdded > 0)
            ShowToast(_loc.Format("ToastImportedWithFoldersFormat", added, foldersAdded, skipped));
        else if (added > 0)
            ShowToast(_loc.Format("ToastImportedFormat", added, skipped));
        else if (foldersAdded > 0)
            ShowToast(_loc.Format("ToastImportedFoldersFormat", foldersAdded));
        else if (errors.Count > 0)
            ShowToast(string.Join("  ", errors.Take(2)), isError: true);
        else if (skipped > 0)
            ShowToast(_loc.Format("ToastImportNone", skipped));
        else
            ShowToast(_loc.Get("ToastImportEmpty"), isError: true);

        if (focusLinkId is not null)
            await ShowLinkAsync(focusLinkId);

        if (added > 0 &&
            _services.Settings.AutoAnalyzeAfterImport &&
            _services.ActiveProvider is not null)
        {
            var newTargets = _allLinks.Where(l => !l.IsArchived && !l.GitHubDmca && l.AnalysisStatus is AnalysisStatus.New or AnalysisStatus.Failed).ToList();
            if (newTargets.Count > 0)
                await RunAnalysisAsync(newTargets);
        }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedLink is null)
            return;
        await DeleteWithConfirmationAsync([SelectedLink.Id]);
    }

    [RelayCommand]
    private async Task DeleteCheckedAsync()
    {
        var ids = _checkedIds.ToList();
        if (ids.Count == 0)
            return;
        await DeleteWithConfirmationAsync(ids);
    }

    private async Task DeleteWithConfirmationAsync(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
            return;

        if (_virtualFolderFilter is not null)
        {
            var virtualFolder = _allVirtualFolders.FirstOrDefault(f =>
                string.Equals(f.Id, _virtualFolderFilter, StringComparison.Ordinal));
            var confirmed = ConfirmFolderDeleteAsync is not null
                ? await ConfirmFolderDeleteAsync(
                    _loc.Get("VirtualFolderRemoveLinksConfirmTitle"),
                    _loc.Format("VirtualFolderRemoveLinksConfirmMessageFormat", virtualFolder?.Path ?? string.Empty, ids.Count))
                : ConfirmDeleteAsync is null || await ConfirmDeleteAsync(ids.Count);
            if (!confirmed)
                return;
            try
            {
                var result = await _services.Repository.RemoveLinksFromVirtualFolderAsync(_virtualFolderFilter, ids);
                await ReloadLinksAsync();
                ShowToast(_loc.Format("ToastLinksRemovedFromVirtualFolderFormat", result.MembershipsRemoved, result.LinksDeleted));
            }
            catch (Exception ex)
            {
                ShowToast(FolderErrorMessage(ex), isError: true);
            }
            return;
        }

        if (_folderFilter is not null)
        {
            var folder = _allFolders.FirstOrDefault(f => string.Equals(f.Id, _folderFilter, StringComparison.Ordinal));
            var confirmed = ConfirmFolderDeleteAsync is not null
                ? await ConfirmFolderDeleteAsync(
                    _loc.Get("FolderRemoveLinksConfirmTitle"),
                    _loc.Format("FolderRemoveLinksConfirmMessageFormat", folder?.Path ?? string.Empty, ids.Count))
                : ConfirmDeleteAsync is null || await ConfirmDeleteAsync(ids.Count);
            if (!confirmed)
                return;
            try
            {
                var result = await _services.Repository.DeleteLinksFromFolderAsync(_folderFilter, ids);
                await ReloadLinksAsync();
                ShowToast(_loc.Format("ToastLinksRemovedFromFolderFormat", result.Detached, result.Trashed));
            }
            catch (Exception ex)
            {
                ShowToast(FolderErrorMessage(ex), isError: true);
            }
            return;
        }

        if (ConfirmDeleteAsync is not null && !await ConfirmDeleteAsync(ids.Count))
            return;

        try
        {
            await _services.Repository.DeleteLinksAsync(ids);
            RemoveLinksFromMemory(ids);
            RefreshAfterCollectionMutation();
            ShowToast(
                _loc.Format("ToastDeletedFormat", ids.Count),
                actionText: _loc.Get("ToastUndo"),
                action: async () =>
                {
                    var result = await _services.Repository.RestoreLinksAsync(ids);
                    await ReloadLinksAsync();
                    ShowToast(result.Restored > 0
                        ? _loc.Format("ToastUndoRestoredFormat", result.Restored)
                        : _loc.Get("ToastUndoNothing"));
                });
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    // ---------------------------------------------------------------------
    // AI analysis batch
    // ---------------------------------------------------------------------

    [RelayCommand]
    private async Task AnalyzePrimaryAsync()
    {
        if (IsAnalyzing)
            return;
        if (_services.ActiveProvider is null)
        {
            ShowToast(_loc.Get("ToastNoProvider"), isError: true);
            RequestOpenSettings?.Invoke();
            return;
        }

        List<LinkRecord> targets;
        if (_checkedIds.Count > 0)
        {
            var checkedLinks = _allLinks.Where(l => _checkedIds.Contains(l.Id)).ToList();
            targets = checkedLinks.Where(l => !l.GitHubDmca).ToList();
            if (targets.Count == 0 && checkedLinks.Any(l => l.GitHubDmca))
            {
                ShowToast(_loc.Get("ToastAnalysisDmcaSkipped"));
                return;
            }
        }
        else
        {
            targets = EnumerateDirectoryLinks()
                .Where(l => !l.GitHubDmca && l.AnalysisStatus is AnalysisStatus.New or AnalysisStatus.Failed)
                .ToList();
        }

        if (targets.Count == 0)
        {
            ShowToast(_loc.Get("ToastAnalysisNothing"));
            return;
        }

        await RunAnalysisAsync(targets);
    }

    [RelayCommand]
    private async Task AnalyzeSelectedOneAsync()
    {
        if (SelectedLink is null || IsAnalyzing)
            return;
        if (_services.ActiveProvider is null)
        {
            ShowToast(_loc.Get("ToastNoProvider"), isError: true);
            RequestOpenSettings?.Invoke();
            return;
        }

        var record = _allLinks.FirstOrDefault(l => l.Id == SelectedLink.Id);
        if (record is null)
            return;
        if (record.GitHubDmca)
        {
            ShowToast(_loc.Get("ToastAnalysisDmcaSkipped"));
            return;
        }
        await RunAnalysisAsync([record]);
    }

    [RelayCommand]
    private void ToggleBatchPanel()
    {
        if (!CanToggleBatchPanel)
            return;
        IsBatchPanelOpen = !IsBatchPanelOpen;
    }

    [RelayCommand]
    private void NavigateToBatchItem(string? linkId)
    {
        if (string.IsNullOrEmpty(linkId))
            return;
        var record = _allLinks.FirstOrDefault(l => string.Equals(l.Id, linkId, StringComparison.Ordinal));
        if (record is null)
            return;

        var alreadyVisible = Links.Any(l => string.Equals(l.Id, linkId, StringComparison.Ordinal));
        if (!alreadyVisible)
            ClearFiltersForNavigation(record);

        var item = Links.FirstOrDefault(l => string.Equals(l.Id, linkId, StringComparison.Ordinal));
        if (item is null)
            return;

        _currentLinkId = linkId;
        SelectedLink = item;
        LinkNavigationRequested?.Invoke(linkId);
    }

    private void ClearFiltersForNavigation(LinkRecord record)
    {
        _suppressViewRefresh = true;
        SearchQuery = string.Empty;
        _suppressViewRefresh = false;
        ResetDetailFilterSelections();
        NavigateToLocation(
            new NavigationLocation(record.IsArchived ? "archived" : "all", null, null, null),
            rebuild: false);
        UpdateSidebarSelectionFlags();
        _currentLinkId = record.Id;
        RebuildView(resetScroll: true);
    }

    [RelayCommand]
    private void CancelAnalysisItem(string? linkId)
    {
        if (string.IsNullOrEmpty(linkId) || !IsAnalyzing)
            return;
        var job = _batchJobs.FirstOrDefault(j => string.Equals(j.Target.Id, linkId, StringComparison.Ordinal));
        if (job is null || job.Finished)
            return;

        if (job.Item.State == AnalysisBatchItemState.Queued)
        {
            try
            {
                job.ItemCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            OnAnalysisItemCanceled(job);
        }
        else if (job.Item.State == AnalysisBatchItemState.Running)
        {
            job.Item.SetState(AnalysisBatchItemState.Canceling);
            try
            {
                job.ItemCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    [RelayCommand]
    private void CancelAnalysis()
    {
        if (!IsAnalyzing || _analysisCts is null)
            return;

        _batchCancelAllRequested = true;
        foreach (var job in _batchJobs)
        {
            if (job.Finished)
                continue;
            if (job.Item.State is AnalysisBatchItemState.Queued or AnalysisBatchItemState.Running)
                job.Item.SetState(AnalysisBatchItemState.Canceling);
        }

        // Linked item tokens are cancelled through the root token; CancelAsync keeps the UI thread
        // responsive even if network/LLM stacks register many cancellation callbacks.
        UpdateAnalysisProgress();
        _ = CancelAsyncSafe(_analysisCts);
    }

    private static async Task CancelAsyncSafe(CancellationTokenSource cts)
    {
        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
        }
    }

    private async Task RunAnalysisAsync(IReadOnlyList<LinkRecord> rawTargets)
    {
        var provider = _services.ActiveProvider;
        if (provider is null || rawTargets.Count == 0 || IsAnalyzing)
            return;

        // Hand independent copies to background workers so UI-bound records never mutate off-thread.
        var targets = rawTargets.Select(l => l.Clone()).ToList();

        _batchTotal = targets.Count;
        _batchCompleted = 0;
        _batchSucceeded = 0;
        _batchFailed = 0;
        _batchSkipped = 0;
        _batchCanceled = 0;
        _batchCancelAllRequested = false;
        _batchLastError = null;
        _batchWarning = null;

        BatchItems.Clear();
        _batchJobs.Clear();
        foreach (var target in targets)
        {
            var item = new AnalysisBatchItemViewModel(target, _loc, CancelAnalysisItem);
            BatchItems.Add(item);
            _batchJobs.Add(new AnalysisBatchJob(target, item));
        }

        var analyzingIds = rawTargets.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < _allLinks.Count; i++)
        {
            var record = _allLinks[i];
            if (!analyzingIds.Contains(record.Id))
                continue;
            var analyzing = record.Clone();
            analyzing.AnalysisStatus = AnalysisStatus.Analyzing;
            analyzing.AnalysisError = string.Empty;
            _allLinks[i] = analyzing;
        }

        using var cts = new CancellationTokenSource();
        _analysisCts = cts;
        foreach (var job in _batchJobs)
            job.ItemCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);

        IsBatchPanelOpen = false;
        IsAnalyzing = true;
        UpdateAnalysisProgress();
        RebuildView();

        var context = new AnalysisContext(
            _loc.CurrentLanguage,
            _services.Settings.GitHubToken,
            _services.Settings.FetchPageMetadata,
            _services.NetworkProxy,
            _services.Settings.CustomAnalysisPrompt,
            _services.Settings.AnalysisCategories,
            UseBrowserRender: _services.Settings.BrowserRenderFallback);
        var analysisService = _services.Analysis;
        var aiConcurrency = Math.Clamp(_services.Settings.AnalysisConcurrency, 1, 8);
        var gitHubConcurrency = Math.Clamp(_services.Settings.GitHubConcurrency, 1, 8);
        using var gate = new SemaphoreSlim(Math.Max(aiConcurrency, gitHubConcurrency), Math.Max(aiConcurrency, gitHubConcurrency));
        var canceled = false;
        string? unexpectedError = null;

        try
        {
            var workers = _batchJobs.Select(async job =>
            {
                var token = job.ItemCts!.Token;
                var acquired = false;
                try
                {
                    try
                    {
                        await gate.WaitAsync(token).ConfigureAwait(false);
                        acquired = true;
                    }
                    catch (OperationCanceledException)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => OnAnalysisItemCanceled(job));
                        return;
                    }

                    if (job.Finished || token.IsCancellationRequested)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => OnAnalysisItemCanceled(job));
                        return;
                    }

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!job.Finished && job.Item.State == AnalysisBatchItemState.Queued)
                            job.Item.SetState(AnalysisBatchItemState.Running);
                    });

                    AnalysisOutcome? outcome = null;
                    string? error = null;
                    var itemCanceled = false;
                    try
                    {
                        outcome = await analysisService.AnalyzeAsync(job.Target, provider, context, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        itemCanceled = true;
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }

                    if (itemCanceled)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => OnAnalysisItemCanceled(job));
                        return;
                    }

                    // Fetch the persisted record on the worker, then apply all UI changes on the UI thread.
                    var fresh = await _services.Repository.GetLinkAsync(job.Target.Id, CancellationToken.None).ConfigureAwait(false);
                    fresh ??= job.Target;
                    await Dispatcher.UIThread.InvokeAsync(() => OnAnalysisItemFinished(job, fresh, outcome, error));
                }
                finally
                {
                    if (acquired)
                        gate.Release();
                }
            }).ToList();

            await Task.WhenAll(workers);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            unexpectedError = ex.Message;
        }
        finally
        {
            foreach (var job in _batchJobs)
            {
                if (!job.Finished)
                    OnAnalysisItemCanceled(job);
                job.ItemCts?.Dispose();
                job.ItemCts = null;
            }
            _batchJobs.Clear();
            if (ReferenceEquals(_analysisCts, cts))
                _analysisCts = null;
            IsBatchPanelOpen = false;
            IsAnalyzing = false;
            await ReloadLinksAsync();
        }

        if (_batchCancelAllRequested || canceled)
        {
            ShowToast(_loc.Format("ToastAnalysisCanceledFormat", _batchCanceled, _batchSucceeded, _batchFailed));
            return;
        }

        if (unexpectedError is not null)
        {
            ShowToast(_loc.Format("ToastAnalysisDoneFormat", _batchSucceeded, _batchFailed) + " " + unexpectedError, isError: true);
            return;
        }

        if (_batchTotal == 1)
        {
            if (_batchCanceled > 0)
            {
                ShowToast(_loc.Format("ToastAnalysisCanceledFormat", _batchCanceled, _batchSucceeded, _batchFailed));
            }
            else if (_batchFailed > 0)
            {
                ShowToast(_batchLastError ?? _loc.Format("ToastAnalysisDoneFormat", 0, 1), isError: true);
            }
            else if (_batchSkipped > 0)
            {
                ShowToast(_loc.Get("ToastAnalysisDmcaSkipped"));
            }
            else if (!string.IsNullOrWhiteSpace(_batchWarning))
            {
                ShowToast(_loc.Format("ToastAnalysisDoneFormat", 1, 0) + " " + _batchWarning, isError: true);
            }
            else
            {
                ShowToast(_loc.Format("ToastAnalysisDoneFormat", 1, 0));
            }

            return;
        }

        var message = _loc.Format("ToastAnalysisDoneFormat", _batchSucceeded, _batchFailed);
        if (_batchSkipped > 0)
            message += " " + _loc.Format("ToastAnalysisSkippedFormat", _batchSkipped);
        if (_batchCanceled > 0)
            message += " " + _loc.Format("ToastAnalysisCanceledSomeFormat", _batchCanceled);
        if (_batchFailed > 0 && !string.IsNullOrWhiteSpace(_batchLastError))
            message += " " + _batchLastError;
        ShowToast(message, isError: _batchFailed > 0 && _batchSucceeded == 0 && _batchCanceled == 0);
    }

    private void OnAnalysisItemFinished(AnalysisBatchJob job, LinkRecord fresh, AnalysisOutcome? outcome, string? error)
    {
        if (job.Finished)
            return;
        job.Finished = true;

        var index = _allLinks.FindIndex(l => l.Id == fresh.Id);
        if (index >= 0)
            _allLinks[index] = fresh;

        _batchCompleted++;
        if (outcome?.Skipped == true)
        {
            _batchSkipped++;
            job.Item.SetState(AnalysisBatchItemState.Skipped);
        }
        else if (outcome is not null)
        {
            _batchSucceeded++;
            job.Item.SetState(AnalysisBatchItemState.Done);
        }
        else
        {
            _batchFailed++;
            job.Item.SetFailed(error);
        }

        if (!string.IsNullOrWhiteSpace(outcome?.Warning))
            _batchWarning = outcome.Warning;
        if (!string.IsNullOrWhiteSpace(error))
            _batchLastError = error;

        RebuildView();
        UpdateAnalysisProgress();
    }

    private void OnAnalysisItemCanceled(AnalysisBatchJob job)
    {
        if (job.Finished)
            return;
        job.Finished = true;

        var index = _allLinks.FindIndex(l => l.Id == job.Target.Id);
        if (index >= 0)
        {
            var restored = job.Target.Clone();
            if (restored.AnalysisStatus == AnalysisStatus.Analyzing)
                restored.AnalysisStatus = AnalysisStatus.New;
            _allLinks[index] = restored;
        }

        job.Item.SetState(AnalysisBatchItemState.Canceled);
        _batchCompleted++;
        _batchCanceled++;
        if (!_batchCancelAllRequested)
            RebuildView();
        UpdateAnalysisProgress();
    }

    private void UpdateAnalysisProgress()
    {
        var total = Math.Max(1, _batchTotal);
        ProgressValue = Math.Clamp(_batchCompleted * 100d / total, 0, 100);
        if (_batchTotal <= 0)
        {
            AnalyzingProgressText = _loc.Get("AnalysisQueued");
            return;
        }
        var format = _batchCancelAllRequested && IsAnalyzing ? "AnalyzingCancelingFormat" : "AnalyzingProgressFormat";
        AnalyzingProgressText = _loc.Format(format, Math.Min(_batchCompleted, _batchTotal), _batchTotal);
    }

    private sealed class AnalysisBatchJob
    {
        public AnalysisBatchJob(LinkRecord target, AnalysisBatchItemViewModel item)
        {
            Target = target;
            Item = item;
        }

        public LinkRecord Target { get; }
        public AnalysisBatchItemViewModel Item { get; }
        public CancellationTokenSource? ItemCts { get; set; }
        public bool Finished { get; set; }
    }

    // ---------------------------------------------------------------------
    // Detail actions: open, copy, sync GitHub
    // ---------------------------------------------------------------------

    [RelayCommand]
    private void OpenSelected()
    {
        if (SelectedLink is null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(SelectedLink.Url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task CopySelectedUrlAsync()
    {
        if (SelectedLink is null)
            return;
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow?.Clipboard is { } clipboard)
            {
                await clipboard.SetValueAsync(DataFormat.Text, SelectedLink.Url);
                ShowToast(_loc.Get("ToastCopied"));
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task SyncGitHubSelectedAsync()
    {
        if (SelectedLink is null || IsSyncingGitHub || !SelectedLink.HasGitHubRepo)
            return;

        var linkId = SelectedLink.Id;
        var clone = SelectedLink.Model.Clone();
        IsSyncingGitHub = true;
        try
        {
            await _services.Analysis.SyncGitHubAsync(clone, _services.Settings.GitHubToken, _loc.IsChinese);
            await ReloadLinksAsync(linkId);
            ShowToast(_loc.Get("ToastGitHubSynced"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await ReloadLinksAsync(linkId);
            ShowToast(_loc.Format("ToastGitHubSyncFailed", ex.Message), isError: true);
        }
        finally
        {
            IsSyncingGitHub = false;
        }
    }

    // ---------------------------------------------------------------------
    // Single-link URL cleanup
    // ---------------------------------------------------------------------

    [RelayCommand]
    private async Task CleanSelectedAsync()
    {
        if (SelectedLink is null)
            return;
        var linkId = SelectedLink.Id;
        try
        {
            var preview = await _services.Repository.PreviewLinkCleanupForLinkAsync(linkId, LinkCleanupPresets.Quick);
            if (preview.TotalCount == 0)
            {
                ShowToast(_loc.Get("ToastLinkCleanupNoChange"));
                return;
            }

            var change = preview.Changes[0];
            if (change.Conflict)
            {
                ShowToast(_loc.Get("ToastLinkCleanupConflict"), isError: true);
                return;
            }

            if (ConfirmLinkCleanupAsync is not null &&
                !await ConfirmLinkCleanupAsync(change))
            {
                return;
            }

            var result = await _services.Repository.ApplyLinkCleanupForLinkAsync(linkId, LinkCleanupPresets.Quick);
            await ReloadLinksAsync(linkId);
            if (result.Updated == 0)
            {
                ShowToast(_loc.Get("ToastLinkCleanupNoChange"));
                return;
            }

            ShowToast(
                _loc.Get("ToastLinkCleaned"),
                actionText: _loc.Get("ToastUndo"),
                action: async () =>
                {
                    if (!await _services.Repository.SetLinkUrlAsync(linkId, change.OldUrl, change.Title))
                        return;
                    await ReloadLinksAsync(linkId);
                    ShowToast(_loc.Get("ToastLinkCleanupUndone"));
                });
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task DeepCleanSelectedAsync()
    {
        if (SelectedLink is null || RequestOpenCleanupPanel is null)
            return;
        var linkId = SelectedLink.Id;
        try
        {
            var changed = await RequestOpenCleanupPanel(linkId);
            await ReloadLinksAsync(linkId);
            if (changed)
                ShowToast(_loc.Get("ToastLinkCleaned"));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    // ---------------------------------------------------------------------
    // Manual sorting (drag reorder)
    // ---------------------------------------------------------------------

    /// <summary>Moves a dragged visible link before the target link in manual sort mode.</summary>
    public async Task ReorderVisibleAsync(string draggedId, string targetId)
    {
        if (!IsManualSort || string.Equals(draggedId, targetId, StringComparison.Ordinal))
            return;

        var original = Links.Select(l => l.Id).ToList();
        var from = original.IndexOf(draggedId);
        var to = original.IndexOf(targetId);
        if (from < 0 || to < 0)
            return;

        var reordered = new List<string>(original);
        reordered.RemoveAt(from);
        var targetIndex = reordered.IndexOf(targetId);
        reordered.Insert(targetIndex, draggedId);

        try
        {
            if (!await _services.Repository.ReorderLinksAsync(reordered))
                return;
            await ReloadLinksAsync(draggedId);
            ShowToast(
                _loc.Get("ToastLinksReordered"),
                actionText: _loc.Get("ToastUndo"),
                action: async () =>
                {
                    await _services.Repository.ReorderLinksAsync(original);
                    await ReloadLinksAsync(draggedId);
                    ShowToast(_loc.Get("ToastReorderUndone"));
                });
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    // ---------------------------------------------------------------------
    // Export current view / selection to CSV or Markdown
    // ---------------------------------------------------------------------

    private List<LinkRecord> CollectExportTargets()
    {
        var ordered = Links
            .Select(item => _allLinks.FirstOrDefault(l => l.Id == item.Id))
            .Where(l => l is not null)
            .Select(l => l!)
            .ToList();
        if (_checkedIds.Count == 0)
            return ordered;
        var selected = ordered.Where(l => _checkedIds.Contains(l.Id)).ToList();
        return selected.Count > 0 ? selected : _allLinks.Where(l => _checkedIds.Contains(l.Id)).ToList();
    }

    [RelayCommand]
    private Task ExportCurrentCsvAsync() => ExportCurrentAsync(csv: true);

    [RelayCommand]
    private Task ExportCurrentMarkdownAsync() => ExportCurrentAsync(csv: false);

    private async Task ExportCurrentAsync(bool csv)
    {
        if (PickExportPath is null)
            return;
        var targets = CollectExportTargets();
        if (targets.Count == 0)
        {
            ShowToast(_loc.Get("ToastExportEmpty"), isError: true);
            return;
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var path = await PickExportPath(
            _loc.Get(csv ? "ExportCsvPickerTitle" : "ExportMarkdownPickerTitle"),
            $"Kumoa-links-{stamp}.{(csv ? "csv" : "md")}",
            csv ? "csv" : "md");
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (csv)
                await _services.Backup.ExportLinksCsvAsync(path, targets);
            else
                await _services.Backup.ExportLinksMarkdownAsync(path, targets, _loc.Get("ExportMarkdownTitle"), _loc.Get("CleanupUnfiled"));
            ShowToast(_loc.Format("ToastExportedLinksFormat", targets.Count, Path.GetFileName(path)));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    // ---------------------------------------------------------------------
    // Manual page snapshot capture (offline reading)
    // ---------------------------------------------------------------------

    [RelayCommand]
    private async Task CapturePageSnapshotAsync()
    {
        if (IsCapturingSnapshot || SelectedLink is null)
            return;
        var record = _allLinks.FirstOrDefault(l => string.Equals(l.Id, SelectedLink.Id, StringComparison.Ordinal));
        if (record is null)
            return;
        if (!UrlNormalizer.TryNormalize(record.Url, out _, out var uri) || uri is null)
        {
            ShowToast(_loc.Get("ToastSnapshotEmpty"), isError: true);
            return;
        }

        IsCapturingSnapshot = true;
        try
        {
            var page = await _services.Pages.FetchAsync(
                uri,
                allowBrowserFallback: _services.Settings.BrowserRenderFallback);
            if (page is null ||
                (string.IsNullOrWhiteSpace(page.Title) &&
                 string.IsNullOrWhiteSpace(page.Description) &&
                 string.IsNullOrWhiteSpace(page.Excerpt) &&
                 string.IsNullOrWhiteSpace(page.Content)))
            {
                ShowToast(_loc.Get("ToastSnapshotEmpty"), isError: true);
                return;
            }

            await _services.Repository.AddPageSnapshotAsync(record.Id, record.Url, page);
            if (string.IsNullOrWhiteSpace(record.Description) && !string.IsNullOrWhiteSpace(page.Description))
                await _services.Repository.UpdateDescriptionIfEmptyAsync(record.Id, page.Description);
            await ReloadLinksAsync(record.Id);
            if (SelectedLink is { } selected && string.Equals(selected.Id, record.Id, StringComparison.Ordinal))
                await LoadHistoryAsync(selected);
            ShowToast(_loc.Get("ToastSnapshotSaved"));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
        finally
        {
            IsCapturingSnapshot = false;
        }
    }

    // ---------------------------------------------------------------------
    // Link health check
    // ---------------------------------------------------------------------

    [RelayCommand]
    private async Task CheckLinksAsync()
    {
        if (IsCheckingLinks || IsAnalyzing)
            return;

        List<LinkRecord> targets;
        if (_checkedIds.Count > 0)
        {
            targets = _allLinks.Where(l => _checkedIds.Contains(l.Id)).ToList();
        }
        else
        {
            targets = Links
                .Select(item => _allLinks.FirstOrDefault(l => l.Id == item.Id))
                .Where(l => l is not null)
                .Select(l => l!)
                .ToList();
        }

        if (targets.Count == 0)
        {
            ShowToast(_loc.Get("ToastLinkCheckNothing"));
            return;
        }
        await RunLinkCheckAsync(targets);
    }

    [RelayCommand]
    private async Task CheckSelectedLinkAsync()
    {
        if (IsCheckingLinks || IsAnalyzing || SelectedLink is null)
            return;
        var record = _allLinks.FirstOrDefault(l => l.Id == SelectedLink.Id);
        if (record is null)
            return;
        await RunLinkCheckAsync([record]);
    }

    [RelayCommand]
    private void CancelLinkCheck() => _checkCts?.Cancel();

    private async Task RunLinkCheckAsync(IReadOnlyList<LinkRecord> rawTargets)
    {
        if (rawTargets.Count == 0 || IsCheckingLinks || IsAnalyzing)
            return;

        var targets = rawTargets.Select(l => l.Clone()).ToList();
        _checkTotal = targets.Count;
        _checkCompleted = 0;
        _checkOk = 0;
        _checkBroken = 0;
        _checkRestricted = 0;

        using var cts = new CancellationTokenSource();
        _checkCts = cts;
        IsCheckingLinks = true;
        UpdateCheckProgress();

        var checker = _services.LinkChecker;
        using var gate = new SemaphoreSlim(4, 4);
        var canceled = false;
        try
        {
            var workers = targets.Select(async target =>
            {
                await gate.WaitAsync(cts.Token).ConfigureAwait(false);
                try
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var result = await checker.CheckAsync(target.Url, cts.Token).ConfigureAwait(false);
                    await _services.Repository.UpdateLinkCheckAsync(
                        target.Id,
                        result.Status,
                        result.HttpStatusCode,
                        result.Error,
                        DateTimeOffset.UtcNow,
                        CancellationToken.None).ConfigureAwait(false);
                    var fresh = await _services.Repository.GetLinkAsync(target.Id, CancellationToken.None).ConfigureAwait(false);
                    if (fresh is not null)
                        await Dispatcher.UIThread.InvokeAsync(() => OnLinkCheckItemFinished(fresh, result.Status));
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            await Task.WhenAll(workers);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        finally
        {
            if (ReferenceEquals(_checkCts, cts))
                _checkCts = null;
            IsCheckingLinks = false;
            await ReloadLinksAsync();
        }

        if (canceled)
        {
            ShowToast(_loc.Get("ToastLinkCheckCanceled"));
            return;
        }

        ShowToast(_loc.Format("ToastLinkCheckDoneFormat", _checkCompleted, _checkOk, _checkBroken, _checkRestricted));
    }

    private void OnLinkCheckItemFinished(LinkRecord fresh, LinkHealthStatus status)
    {
        var index = _allLinks.FindIndex(l => l.Id == fresh.Id);
        if (index >= 0)
            _allLinks[index] = fresh;

        _checkCompleted++;
        switch (status)
        {
            case LinkHealthStatus.Ok:
                _checkOk++;
                break;
            case LinkHealthStatus.Broken:
                _checkBroken++;
                break;
            case LinkHealthStatus.Restricted:
                _checkRestricted++;
                break;
        }

        RebuildView();
        UpdateCheckProgress();
    }

    private void UpdateCheckProgress()
    {
        var total = Math.Max(1, _checkTotal);
        CheckingProgressValue = Math.Clamp(_checkCompleted * 100d / total, 0, 100);
        CheckingProgressText = _loc.Format("CheckingLinksProgressFormat", Math.Min(_checkCompleted, _checkTotal), _checkTotal);
    }

    private async Task TryCreateSafetySnapshotAsync(string label, string kind)
    {
        try
        {
            await _services.Backup.CreateSafetySnapshotAsync(label, kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A snapshot failure should not block the import or deletion the user asked for.
        }
    }

    // ---------------------------------------------------------------------
    // Toasts & service events
    // ---------------------------------------------------------------------

    public void ShowToast(string message, bool isError = false, string? actionText = null, Func<Task>? action = null)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        var cts = new CancellationTokenSource();
        _toastCts = cts;
        _toastAction = action;
        ToastActionText = action is null ? string.Empty : actionText ?? string.Empty;
        HasToastAction = action is not null;
        ToastMessage = message;
        IsToastError = isError;
        IsToastVisible = true;
        _ = HideToastLaterAsync(cts, action is not null ? 7000 : isError ? 6500 : 4000);
    }

    [RelayCommand]
    private async Task InvokeToastActionAsync()
    {
        var action = _toastAction;
        _toastAction = null;
        HasToastAction = false;
        ToastActionText = string.Empty;
        _toastCts?.Cancel();
        IsToastVisible = false;
        if (action is null)
            return;

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, isError: true);
        }
    }

    private async Task HideToastLaterAsync(CancellationTokenSource cts, int delayMilliseconds)
    {
        try
        {
            await Task.Delay(delayMilliseconds, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ReferenceEquals(_toastCts, cts))
            IsToastVisible = false;
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastCts?.Cancel();
        _toastAction = null;
        HasToastAction = false;
        ToastActionText = string.Empty;
        IsToastVisible = false;
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        RefreshSortOptions();
        RefreshFilterOptions();
        RefreshDetailFilterOptions();
        RebuildView();
        NotifyComputedState();
    }

    private void OnProvidersChanged(object? sender, EventArgs e)
    {
        NotifyComputedState();
    }
}
