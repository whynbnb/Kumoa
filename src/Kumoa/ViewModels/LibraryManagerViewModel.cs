using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Core.Services;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>Backup/time-slice snapshots and quick group deletion for the whole library.</summary>
public sealed partial class LibraryManagerViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private string _selectedTab = "overview";
    private const int MaxQuickCleanupAnomalies = 20;

    public LibraryManagerViewModel(AppServices services)
    {
        _services = services;
        _loc = services.Localization;
        CleanupModes =
        [
            new CleanupModeOption("category", _loc.Get("CleanupModeCategory")),
            new CleanupModeOption("folder", _loc.Get("CleanupModeFolder")),
            new CleanupModeOption("tag", _loc.Get("CleanupModeTag")),
            new CleanupModeOption("domain", _loc.Get("CleanupModeDomain")),
        ];
        SelectedCleanupMode = CleanupModes[0];
        FolderSyncKinds =
        [
            new FolderSyncKindOption(
                LibrarySyncTargetKinds.Folder,
                _loc.Get("FolderSyncKindFolder"),
                _loc.Get("FolderSyncKindFolderDesc")),
            new FolderSyncKindOption(
                LibrarySyncTargetKinds.Smb,
                _loc.Get("FolderSyncKindSmb"),
                _loc.Get("FolderSyncKindSmbDesc")),
        ];
        SelectedFolderSyncKind = FolderSyncKinds[0];
    }

    /// <summary>Set by the window to ask for a save path; receives the suggested file name.</summary>
    public Func<string, Task<string?>>? PickBackupExportPath { get; set; }
    public Func<string, Task<string?>>? PickHtmlExportPath { get; set; }
    public Func<Task<string?>>? PickBackupImportPath { get; set; }
    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }
    /// <summary>Opens the deep link-cleanup panel with the selected scope and returns true when any link was updated.</summary>
    public Func<LinkCleanupScope, Task<bool>>? OpenDeepCleanHandler { get; set; }
    /// <summary>Opens the add-sync-source dialog and returns true when a source was created.</summary>
    public Func<Task<bool>>? AddSyncSourceHandler { get; set; }
    /// <summary>Opens the edit-sync-source dialog and returns true when the source was updated.</summary>
    public Func<string, Task<bool>>? EditSyncSourceHandler { get; set; }
    /// <summary>Opens the sync browser dialog and returns true when links were added to the library.</summary>
    public Func<string, Task<bool>>? OpenSyncBrowserHandler { get; set; }
    /// <summary>Picks a local/mounted folder for library synchronization.</summary>
    public Func<Task<string?>>? PickFolderSyncPathHandler { get; set; }

    /// <summary>Raised after a restore or deletion actually changes library contents.</summary>
    public event EventHandler? LibraryChanged;

    public ObservableCollection<SnapshotItemViewModel> Snapshots { get; } = [];
    public ObservableCollection<CleanupGroupViewModel> CleanupGroups { get; } = [];
    public ObservableCollection<TrashLinkItemViewModel> DeletedLinks { get; } = [];
    public ObservableCollection<TrashFolderItemViewModel> DeletedFolders { get; } = [];
    public ObservableCollection<ImportRunItemViewModel> ImportRuns { get; } = [];
    public ObservableCollection<SyncSourceItemViewModel> SyncSources { get; } = [];
    public ObservableCollection<LinkCleanupScopeOption> CleanupScopeOptions { get; } = [];
    public ObservableCollection<LinkCleanupAnomalyItemViewModel> QuickCleanupAnomalies { get; } = [];
    public ObservableCollection<CountedNameItemViewModel> TopCategories { get; } = [];
    public ObservableCollection<CountedNameItemViewModel> TopDomains { get; } = [];
    public ObservableCollection<CountedNameItemViewModel> TopTags { get; } = [];
    public IReadOnlyList<CleanupModeOption> CleanupModes { get; }
    public IReadOnlyList<FolderSyncKindOption> FolderSyncKinds { get; }

    [ObservableProperty]
    public partial string StatTotal { get; set; } = "0";

    [ObservableProperty]
    public partial string StatAnalyzed { get; set; } = "0";

    [ObservableProperty]
    public partial string StatPending { get; set; } = "0";

    [ObservableProperty]
    public partial string StatFailed { get; set; } = "0";

    [ObservableProperty]
    public partial string StatFavorites { get; set; } = "0";

    [ObservableProperty]
    public partial string StatGitHub { get; set; } = "0";

    [ObservableProperty]
    public partial string StatBroken { get; set; } = "0";

    [ObservableProperty]
    public partial string StatArchived { get; set; } = "0";

    [ObservableProperty]
    public partial string StatFolders { get; set; } = "0";

    [ObservableProperty]
    public partial string StatTags { get; set; } = "0";

    [ObservableProperty]
    public partial string StatCategories { get; set; } = "0";

    [ObservableProperty]
    public partial string StatTrashLinks { get; set; } = "0";

    [ObservableProperty]
    public partial string StatTrashFolders { get; set; } = "0";

    [ObservableProperty]
    public partial CleanupModeOption SelectedCleanupMode { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string BusyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    public partial string QuickCleanupSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string QuickCleanupAnomalySummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string QuickCleanupAnomalyCappedText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial LinkCleanupScopeOption? SelectedCleanupScopeOption { get; set; }

    [ObservableProperty]
    public partial FolderSyncKindOption SelectedFolderSyncKind { get; set; }

    [ObservableProperty]
    public partial string FolderSyncPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncSmbDomain { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncSmbUsername { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncSmbPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool FolderSyncStatusIsError { get; set; }

    [ObservableProperty]
    public partial bool HasFolderSyncStatus { get; set; }

    [ObservableProperty]
    public partial string FolderSyncVersionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncTargetText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncLastSyncText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncDeviceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncCountsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncStateText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FolderSyncMarkerText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool FolderSyncHasState { get; set; }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasSnapshots => Snapshots.Count > 0;
    public bool HasNoSnapshots => Snapshots.Count == 0;
    public bool HasCleanupGroups => CleanupGroups.Count > 0;
    public bool HasNoCleanupGroups => CleanupGroups.Count == 0;
    public bool HasQuickCleanupAnomalies => QuickCleanupAnomalies.Count > 0;
    public bool HasQuickCleanupAnomalyCappedText => !string.IsNullOrWhiteSpace(QuickCleanupAnomalyCappedText);
    public bool HasDeletedLinks => DeletedLinks.Count > 0;
    public bool HasDeletedFolders => DeletedFolders.Count > 0;
    public bool HasNoTrashItems => DeletedLinks.Count == 0 && DeletedFolders.Count == 0;
    public bool HasImportRuns => ImportRuns.Count > 0;
    public bool HasNoImportRuns => ImportRuns.Count == 0;
    public bool HasSyncSources => SyncSources.Count > 0;
    public bool HasNoSyncSources => SyncSources.Count == 0;
    public bool HasAnySyncSources => SyncSources.Count > 0;
    public bool IsFolderSyncSmb => SelectedFolderSyncKind.Kind == LibrarySyncTargetKinds.Smb;
    public bool IsFolderSyncFolder => !IsFolderSyncSmb;
    public string CleanupGroupCountText => _loc.Format("CleanupGroupCountFormat", CleanupGroups.Count);

    public bool HasTopCategories => TopCategories.Count > 0;
    public bool HasNoTopCategories => TopCategories.Count == 0;
    public bool HasTopDomains => TopDomains.Count > 0;
    public bool HasNoTopDomains => TopDomains.Count == 0;
    public bool HasTopTags => TopTags.Count > 0;
    public bool HasNoTopTags => TopTags.Count == 0;

    public bool IsOverviewTab => _selectedTab == "overview";
    public bool IsBackupTab => _selectedTab == "backup";
    public bool IsCleanupTab => _selectedTab == "cleanup";
    public bool IsLinkCleanupTab => _selectedTab == "linkcleanup";
    public bool IsTrashTab => _selectedTab == "trash";
    public bool IsImportsTab => _selectedTab == "imports";
    public bool IsSyncTab => _selectedTab == "sync";
    public bool IsFolderSyncTab => _selectedTab == "foldersync";

    public string PageTitle => _loc.Get(_selectedTab switch
    {
        "overview" => "ManagerTitleOverview",
        "cleanup" => "ManagerTitleCleanup",
        "linkcleanup" => "ManagerTitleLinkCleanup",
        "trash" => "ManagerTitleTrash",
        "imports" => "ManagerTitleImports",
        "sync" => "ManagerTitleSync",
        "foldersync" => "ManagerTitleFolderSync",
        _ => "ManagerTitleBackup",
    });

    public string PageSubtitle => _loc.Get(_selectedTab switch
    {
        "overview" => "ManagerSubtitleOverview",
        "cleanup" => "ManagerSubtitleCleanup",
        "linkcleanup" => "ManagerSubtitleLinkCleanup",
        "trash" => "ManagerSubtitleTrash",
        "imports" => "ManagerSubtitleImports",
        "sync" => "ManagerSubtitleSync",
        "foldersync" => "ManagerSubtitleFolderSync",
        _ => "ManagerSubtitleBackup",
    });

    public string PageTip => _loc.Get(_selectedTab switch
    {
        "overview" => "ManagerTipOverview",
        "cleanup" => "ManagerTipCleanup",
        "linkcleanup" => "ManagerTipLinkCleanup",
        "trash" => "ManagerTipTrash",
        "imports" => "ManagerTipImports",
        "sync" => "ManagerTipSync",
        "foldersync" => "ManagerTipFolderSync",
        _ => "ManagerTipBackup",
    });

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnFolderSyncStatusMessageChanged(string value)
        => OnPropertyChanged(nameof(HasFolderSyncStatus));

    partial void OnSelectedFolderSyncKindChanged(FolderSyncKindOption value)
    {
        OnPropertyChanged(nameof(IsFolderSyncSmb));
        OnPropertyChanged(nameof(IsFolderSyncFolder));
    }

    partial void OnSelectedCleanupModeChanged(CleanupModeOption value)
    {
        if (!_initialized)
            return;
        _ = LoadCleanupGroupsSafeAsync();
    }

    partial void OnSelectedCleanupScopeOptionChanged(LinkCleanupScopeOption? value)
    {
        if (!_initialized || _suppressCleanupScopeRefresh)
            return;
        _ = LoadLinkCleanupSummarySafeAsync();
    }

    private bool _initialized;
    private bool _suppressCleanupScopeRefresh;
    private int _cleanupSummaryVersion;

    private LinkCleanupScope CurrentCleanupScope => SelectedCleanupScopeOption?.Scope ?? LinkCleanupScopes.All;
    private string CurrentCleanupScopeName => SelectedCleanupScopeOption?.Name ?? _loc.Get("NavAll");

    public async Task InitializeAsync()
    {
        _initialized = true;
        await RunBusyAsync(_loc.Get("ManagerLoading"), async () =>
        {
            await LoadStatsAsync();
            await LoadSnapshotsAsync();
            await LoadCleanupGroupsAsync();
            await LoadLinkCleanupScopeOptionsAsync();
            await LoadLinkCleanupSummaryAsync();
            await LoadTrashAsync();
            await LoadImportsAsync();
            await LoadSyncSourcesAsync();
            await LoadFolderSyncSettingsAsync();
        });
    }

    /// <summary>Switches to a manager tab (used by the sync toolbar shortcut).</summary>
    public Task OpenTabAsync(string tab) => SelectTabAsync(tab);

    [RelayCommand]
    private async Task SelectTabAsync(string tab)
    {
        if (tab is not ("overview" or "backup" or "cleanup" or "linkcleanup" or "trash" or "imports" or "sync" or "foldersync") || _selectedTab == tab)
            return;
        _selectedTab = tab;
        OnPropertyChanged(nameof(IsOverviewTab));
        OnPropertyChanged(nameof(IsBackupTab));
        OnPropertyChanged(nameof(IsCleanupTab));
        OnPropertyChanged(nameof(IsLinkCleanupTab));
        OnPropertyChanged(nameof(IsTrashTab));
        OnPropertyChanged(nameof(IsImportsTab));
        OnPropertyChanged(nameof(IsSyncTab));
        OnPropertyChanged(nameof(IsFolderSyncTab));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageSubtitle));
        OnPropertyChanged(nameof(PageTip));
        switch (_selectedTab)
        {
            case "overview":
                await RunBusyAsync(_loc.Get("ManagerLoading"), LoadStatsAsync);
                break;
            case "backup":
                await RunBusyAsync(_loc.Get("ManagerLoading"), LoadSnapshotsAsync);
                break;
            case "cleanup":
                await RunBusyAsync(_loc.Get("ManagerLoading"), LoadCleanupGroupsAsync);
                break;
            case "linkcleanup":
                await RunBusyAsync(_loc.Get("ManagerLoading"), async () =>
                {
                    await LoadLinkCleanupScopeOptionsAsync();
                    await LoadLinkCleanupSummaryAsync();
                });
                break;
            case "trash":
                await RunBusyAsync(_loc.Get("ManagerLoading"), LoadTrashAsync);
                break;
            case "imports":
                await RunBusyAsync(_loc.Get("ManagerLoading"), LoadImportsAsync);
                break;
            case "sync":
                await RunBusyAsync(_loc.Get("ManagerLoading"), LoadSyncSourcesAsync);
                break;
            case "foldersync":
                await RunBusyAsync(_loc.Get("ManagerLoading"), LoadFolderSyncStateAsync);
                break;
        }
    }

    // ---------------------------------------------------------------------
    // Overview statistics
    // ---------------------------------------------------------------------

    private async Task LoadStatsAsync()
    {
        var stats = await _services.Repository.GetLibraryStatsAsync();
        static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

        StatTotal = N(stats.TotalLinks);
        StatAnalyzed = N(stats.AnalyzedLinks);
        StatPending = N(stats.PendingLinks);
        StatFailed = N(stats.FailedLinks);
        StatFavorites = N(stats.FavoriteLinks);
        StatGitHub = N(stats.GitHubLinks);
        StatBroken = N(stats.BrokenLinks);
        StatArchived = N(stats.ArchivedLinks);
        StatFolders = N(stats.FolderCount);
        StatTags = N(stats.TagCount);
        StatCategories = N(stats.CategoryCount);
        StatTrashLinks = N(stats.TrashLinks);
        StatTrashFolders = N(stats.TrashFolders);

        static void Fill(ObservableCollection<CountedNameItemViewModel> target, IReadOnlyList<CountedName> source)
        {
            target.Clear();
            foreach (var item in source)
                target.Add(new CountedNameItemViewModel(item.Name, item.Count.ToString(CultureInfo.InvariantCulture)));
        }

        Fill(TopCategories, stats.TopCategories);
        Fill(TopDomains, stats.TopDomains);
        Fill(TopTags, stats.TopTags);
        OnPropertyChanged(nameof(HasTopCategories));
        OnPropertyChanged(nameof(HasNoTopCategories));
        OnPropertyChanged(nameof(HasTopDomains));
        OnPropertyChanged(nameof(HasNoTopDomains));
        OnPropertyChanged(nameof(HasTopTags));
        OnPropertyChanged(nameof(HasNoTopTags));
    }

    // ---------------------------------------------------------------------
    // Backup & snapshots
    // ---------------------------------------------------------------------

    [RelayCommand]
    private async Task CreateSnapshotAsync()
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerCreatingSnapshot"), async () =>
        {
            var info = await _services.Backup.CreateSnapshotAsync(_loc.Get("SnapshotLabelManual"), "manual");
            await LoadSnapshotsAsync();
            SetStatus(_loc.Format("SnapshotCreateSuccessFormat", FormatTime(info.CreatedAtUtc)));
        });
    }

    [RelayCommand]
    private async Task ExportBackupAsync()
    {
        if (IsBusy || PickBackupExportPath is null)
            return;
        var path = await PickBackupExportPath($"Kumoa-backup-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        if (string.IsNullOrWhiteSpace(path))
            return;
        await RunBusyAsync(_loc.Get("ManagerExporting"), async () =>
        {
            await _services.Backup.ExportBackupAsync(path);
            SetStatus(_loc.Format("BackupExportSuccessFormat", Path.GetFileName(path)));
        });
    }

    [RelayCommand]
    private async Task ExportHtmlAsync()
    {
        if (IsBusy || PickHtmlExportPath is null)
            return;
        var path = await PickHtmlExportPath($"Kumoa-bookmarks-{DateTime.Now:yyyyMMdd-HHmmss}.html");
        if (string.IsNullOrWhiteSpace(path))
            return;
        await RunBusyAsync(_loc.Get("ManagerExporting"), async () =>
        {
            await _services.Backup.ExportBookmarksHtmlAsync(path);
            SetStatus(_loc.Format("HtmlExportSuccessFormat", Path.GetFileName(path)));
        });
    }

    [RelayCommand]
    private async Task ImportBackupAsync()
    {
        if (IsBusy || PickBackupImportPath is null)
            return;
        var path = await PickBackupImportPath();
        if (string.IsNullOrWhiteSpace(path))
            return;
        await RunBusyAsync(_loc.Get("ManagerReadingBackup"), async () =>
        {
            var backup = await _services.Backup.ReadBackupFileAsync(path);
            var linkCount = backup.Links.Count;
            var folderCount = backup.Folders.Count;
            if (ConfirmAsync is not null &&
                !await ConfirmAsync(
                    _loc.Get("BackupImportConfirmTitle"),
                    _loc.Format("BackupImportConfirmMessageFormat", linkCount, folderCount)))
            {
                return;
            }

            await _services.Backup.CreateSafetySnapshotAsync(_loc.Get("SnapshotLabelBeforeRestore"), "auto-restore");
            await _services.Backup.RestoreBackupAsync(backup);
            await LoadSnapshotsAsync();
            await LoadCleanupGroupsAsync();
            SetStatus(_loc.Format("BackupImportSuccessFormat", linkCount, folderCount));
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private async Task RestoreSnapshotCoreAsync(string id)
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerRestoringSnapshot"), async () =>
        {
            var snapshot = (await _services.Backup.ListSnapshotsAsync())
                .FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (snapshot is null)
            {
                await LoadSnapshotsAsync();
                throw new InvalidOperationException(_loc.Get("SnapshotNotFound"));
            }

            var label = string.IsNullOrWhiteSpace(snapshot.Label) ? FormatTime(snapshot.CreatedAtUtc) : snapshot.Label;
            if (ConfirmAsync is not null &&
                !await ConfirmAsync(
                    _loc.Get("SnapshotRestoreConfirmTitle"),
                    _loc.Format("SnapshotRestoreConfirmMessageFormat", $"{label}（{FormatTime(snapshot.CreatedAtUtc)}）")))
            {
                return;
            }

            await _services.Backup.CreateSafetySnapshotAsync(_loc.Get("SnapshotLabelBeforeRestore"), "auto-restore");
            await _services.Backup.RestoreSnapshotAsync(id);
            await LoadSnapshotsAsync();
            await LoadCleanupGroupsAsync();
            SetStatus(_loc.Format("SnapshotRestoreSuccessFormat", snapshot.LinkCount, snapshot.FolderCount));
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private async Task ExportSnapshotCoreAsync(string id)
    {
        if (IsBusy || PickBackupExportPath is null)
            return;
        var path = await PickBackupExportPath($"Kumoa-snapshot-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        if (string.IsNullOrWhiteSpace(path))
            return;
        await RunBusyAsync(_loc.Get("ManagerExporting"), async () =>
        {
            await _services.Backup.ExportSnapshotAsync(id, path);
            SetStatus(_loc.Format("SnapshotExportSuccessFormat", Path.GetFileName(path)));
        });
    }

    private async Task DeleteSnapshotCoreAsync(string id)
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerDeleting"), async () =>
        {
            if (ConfirmAsync is not null &&
                !await ConfirmAsync(_loc.Get("SnapshotDeleteConfirmTitle"), _loc.Get("SnapshotDeleteConfirmMessage")))
            {
                return;
            }

            await _services.Backup.DeleteSnapshotAsync(id);
            await LoadSnapshotsAsync();
            SetStatus(_loc.Get("SnapshotDeleteSuccess"));
        });
    }

    private async Task LoadSnapshotsAsync()
    {
        var snapshots = await _services.Backup.ListSnapshotsAsync();
        Snapshots.Clear();
        foreach (var snapshot in snapshots)
        {
            Snapshots.Add(new SnapshotItemViewModel(
                snapshot,
                _loc,
                RestoreSnapshotCoreAsync,
                ExportSnapshotCoreAsync,
                DeleteSnapshotCoreAsync));
        }
        OnPropertyChanged(nameof(HasSnapshots));
        OnPropertyChanged(nameof(HasNoSnapshots));
    }

    // ---------------------------------------------------------------------
    // Group cleanup
    // ---------------------------------------------------------------------

    private async Task LoadCleanupGroupsSafeAsync()
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerLoading"), LoadCleanupGroupsAsync);
    }

    private async Task LoadCleanupGroupsAsync()
    {
        var links = await _services.Repository.GetLinksAsync();
        var folders = await _services.Repository.GetFoldersAsync();
        var mode = SelectedCleanupMode.Key;
        CleanupGroups.Clear();

        if (mode == "category")
        {
            foreach (var group in links
                         .GroupBy(l => (l.Category ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase)
                         .OrderByDescending(g => g.Count())
                         .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = group.Key.Length == 0 ? _loc.Get("CleanupUncategorized") : group.Key;
                AddCleanupGroup(mode, group.Key, name, name, group.Count(), 0);
            }
        }
        else if (mode == "folder")
        {
            var childrenByParent = folders
                .GroupBy(f => string.IsNullOrEmpty(f.ParentId) ? string.Empty : f.ParentId, StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                    StringComparer.Ordinal);
            var directCounts = links
                .Where(l => !string.IsNullOrEmpty(l.FolderId))
                .GroupBy(l => l.FolderId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var subtreeCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            int CountFor(string folderId)
            {
                if (subtreeCounts.TryGetValue(folderId, out var cached))
                    return cached;
                var total = directCounts.GetValueOrDefault(folderId);
                if (childrenByParent.TryGetValue(folderId, out var children))
                {
                    foreach (var child in children)
                        total += CountFor(child.Id);
                }
                subtreeCounts[folderId] = total;
                return total;
            }

            void Append(string parentId, int depth)
            {
                if (!childrenByParent.TryGetValue(parentId, out var children))
                    return;
                foreach (var folder in children)
                {
                    var count = CountFor(folder.Id);
                    if (count > 0)
                        AddCleanupGroup(mode, folder.Id, folder.Name, folder.Path, count, depth);
                    Append(folder.Id, depth + 1);
                }
            }

            var unfiled = links.Count(l => string.IsNullOrEmpty(l.FolderId));
            if (unfiled > 0)
                AddCleanupGroup(mode, string.Empty, _loc.Get("CleanupUnfiled"), _loc.Get("CleanupUnfiled"), unfiled, 0);
            Append(string.Empty, 0);
        }
        else if (mode == "tag")
        {
            foreach (var group in links
                         .SelectMany(l => l.Tags.Select(tag => (Tag: tag, Link: l)))
                         .GroupBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
                         .OrderByDescending(g => g.Select(x => x.Link.Id).Distinct(StringComparer.Ordinal).Count())
                         .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var count = group.Select(x => x.Link.Id).Distinct(StringComparer.Ordinal).Count();
                var key = group.Key;
                AddCleanupGroup(mode, key, "#" + key, "#" + key, count, 0);
            }
        }
        else if (mode == "domain")
        {
            foreach (var group in links
                         .GroupBy(l => (l.Domain ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase)
                         .OrderByDescending(g => g.Count())
                         .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = group.Key.Length == 0 ? _loc.Get("CleanupUnknownDomain") : group.Key;
                AddCleanupGroup(mode, group.Key, name, name, group.Count(), 0);
            }
        }

        OnPropertyChanged(nameof(HasCleanupGroups));
        OnPropertyChanged(nameof(HasNoCleanupGroups));
        OnPropertyChanged(nameof(CleanupGroupCountText));
    }

    private void AddCleanupGroup(string kind, string key, string displayName, string tooltip, int count, int depth)
    {
        CleanupGroups.Add(new CleanupGroupViewModel(
            kind,
            key,
            displayName,
            tooltip,
            count,
            depth,
            _loc.Format("CleanupDeleteButtonFormat", count),
            DeleteCleanupGroupAsync));
    }

    private async Task DeleteCleanupGroupAsync(CleanupGroupViewModel group)
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerDeleting"), async () =>
        {
            var links = await _services.Repository.GetLinksAsync();
            var folders = await _services.Repository.GetFoldersAsync();
            var ids = FindGroupLinkIds(group.Kind, group.Key, links, folders);
            if (ids.Count == 0)
            {
                await LoadCleanupGroupsAsync();
                SetStatus(_loc.Get("CleanupNothingToDelete"));
                return;
            }

            if (ConfirmAsync is not null &&
                !await ConfirmAsync(
                    _loc.Get("CleanupDeleteConfirmTitle"),
                    _loc.Format("CleanupDeleteConfirmMessageFormat", group.DisplayName, ids.Count)))
            {
                return;
            }

            await _services.Repository.DeleteLinksAsync(ids);
            await LoadCleanupGroupsAsync();
            await LoadSnapshotsAsync();
            SetStatus(_loc.Format("CleanupDeletedFormat", group.DisplayName, ids.Count));
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private static List<string> FindGroupLinkIds(
        string kind,
        string key,
        IReadOnlyList<LinkRecord> links,
        IReadOnlyList<FolderRecord> folders)
    {
        switch (kind)
        {
            case "category":
                return links
                    .Where(l => string.Equals((l.Category ?? string.Empty).Trim(), key.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(l => l.Id)
                    .ToList();
            case "tag":
                return links
                    .Where(l => l.Tags.Any(t => string.Equals(t, key, StringComparison.OrdinalIgnoreCase)))
                    .Select(l => l.Id)
                    .ToList();
            case "domain":
                return links
                    .Where(l => string.Equals((l.Domain ?? string.Empty).Trim(), key.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(l => l.Id)
                    .ToList();
            case "folder":
                if (string.IsNullOrEmpty(key))
                    return links.Where(l => string.IsNullOrEmpty(l.FolderId)).Select(l => l.Id).ToList();
                var folderIds = GetFolderSubtreeIds(folders, key);
                return links.Where(l => folderIds.Contains(l.FolderId)).Select(l => l.Id).ToList();
            default:
                return [];
        }
    }

    private static HashSet<string> GetFolderSubtreeIds(IReadOnlyList<FolderRecord> folders, string rootId)
    {
        var children = folders
            .GroupBy(f => string.IsNullOrEmpty(f.ParentId) ? string.Empty : f.ParentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(rootId);
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            if (!ids.Add(id))
                continue;
            if (children.TryGetValue(id, out var list))
            {
                foreach (var child in list)
                    pending.Push(child.Id);
            }
        }
        return ids;
    }

    // ---------------------------------------------------------------------
    // Link cleanup (manual URL cleanup)
    // ---------------------------------------------------------------------

    private async Task LoadLinkCleanupScopeOptionsAsync()
    {
        var selectedScope = SelectedCleanupScopeOption?.Scope ?? LinkCleanupScopes.All;
        var links = await _services.Repository.GetLinksAsync();
        var folders = await _services.Repository.GetFoldersAsync();
        var options = LinkCleanupScopeCatalog.Build(_loc, links, folders);
        _suppressCleanupScopeRefresh = true;
        try
        {
            CleanupScopeOptions.Clear();
            foreach (var option in options)
                CleanupScopeOptions.Add(option);
            SelectedCleanupScopeOption = CleanupScopeOptions.FirstOrDefault(o => o.Scope == selectedScope)
                                         ?? CleanupScopeOptions[0];
        }
        finally
        {
            _suppressCleanupScopeRefresh = false;
        }
    }

    private async Task LoadLinkCleanupSummarySafeAsync()
    {
        try
        {
            await LoadLinkCleanupSummaryAsync();
        }
        catch (Exception ex)
        {
            SetStatus(_loc.Format("ManagerOperationFailedFormat", ex.Message), isError: true);
        }
    }

    private async Task LoadLinkCleanupSummaryAsync()
    {
        var version = Interlocked.Increment(ref _cleanupSummaryVersion);
        var scope = CurrentCleanupScope;
        var scopeName = CurrentCleanupScopeName;
        var preview = await _services.Repository.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick, scope);
        if (version != _cleanupSummaryVersion)
            return;
        if (preview.TotalCount == 0)
            QuickCleanupSummary = _loc.Get("LinkCleanupNoneInScope");
        else if (preview.ConflictCount > 0)
            QuickCleanupSummary = _loc.Format("LinkCleanupQuickSummaryWithConflictsFormat", scopeName, preview.UpdateCount, preview.ConflictCount);
        else
            QuickCleanupSummary = _loc.Format("LinkCleanupQuickSummaryFormat", scopeName, preview.UpdateCount);

        QuickCleanupAnomalies.Clear();
        var conflictBadge = _loc.Get("LinkCleanupAnomalyConflictBadge");
        var conflictTooltip = _loc.Get("LinkCleanupConflictTooltip");
        var invalidBadge = _loc.Get("LinkCleanupAnomalyInvalidBadge");
        var invalidTooltip = _loc.Get("LinkCleanupAnomalyInvalidTooltip");
        var resolveText = _loc.Get("LinkCleanupResolveConflictAction");
        var resolveTooltip = _loc.Get("LinkCleanupResolveConflictTooltip");
        foreach (var issue in preview.Anomalies.Take(MaxQuickCleanupAnomalies))
        {
            var isInvalid = issue.Kind == LinkCleanupIssueKind.InvalidUrl;
            QuickCleanupAnomalies.Add(new LinkCleanupAnomalyItemViewModel(
                issue.LinkId,
                string.IsNullOrWhiteSpace(issue.Title) ? issue.OldUrl : issue.Title,
                issue.OldUrl,
                issue.NewUrl,
                issue.NewTitle,
                issue.Kind,
                isInvalid ? invalidBadge : conflictBadge,
                isInvalid ? invalidTooltip : conflictTooltip,
                resolveText,
                resolveTooltip,
                ResolveQuickCleanupConflictAsync));
        }
        QuickCleanupAnomalySummary = preview.AnomalyCount > 0
            ? _loc.Format("LinkCleanupAnomaliesSummaryFormat", preview.AnomalyCount)
            : string.Empty;
        QuickCleanupAnomalyCappedText = preview.AnomalyCount > MaxQuickCleanupAnomalies
            ? _loc.Format("LinkCleanupAnomaliesCappedFormat", MaxQuickCleanupAnomalies, preview.AnomalyCount)
            : string.Empty;
        OnPropertyChanged(nameof(HasQuickCleanupAnomalies));
        OnPropertyChanged(nameof(HasQuickCleanupAnomalyCappedText));
    }

    private async Task ResolveQuickCleanupConflictAsync(LinkCleanupAnomalyItemViewModel item)
    {
        if (IsBusy || !item.CanResolve)
            return;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(
                _loc.Get("LinkCleanupResolveConflictTitle"),
                _loc.Format("LinkCleanupResolveConflictMessageFormat", item.Title, item.NewUrl)))
        {
            return;
        }

        await RunBusyAsync(_loc.Get("LinkCleanupResolvingConflict"), async () =>
        {
            var result = await _services.Repository.ResolveLinkCleanupConflictAsync(
                item.LinkId, item.NewUrl, item.NewTitle);
            await LoadLinkCleanupScopeOptionsAsync();
            await LoadLinkCleanupSummaryAsync();
            await LoadStatsAsync();
            await LoadCleanupGroupsAsync();
            await LoadSnapshotsAsync();
            await LoadTrashAsync();
            switch (result.Kind)
            {
                case LinkCleanupConflictResolutionKind.MergedIntoExisting:
                    SetStatus(_loc.Format("LinkCleanupConflictResolvedFormat", item.Title));
                    LibraryChanged?.Invoke(this, EventArgs.Empty);
                    break;
                case LinkCleanupConflictResolutionKind.UpdatedInPlace:
                    SetStatus(_loc.Format("LinkCleanupConflictCleanedFormat", item.Title));
                    LibraryChanged?.Invoke(this, EventArgs.Empty);
                    break;
                default:
                    SetStatus(_loc.Get("LinkCleanupAnomalyNotFound"));
                    break;
            }
        });
    }

    [RelayCommand]
    private async Task QuickCleanLinksAsync()
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("LinkCleanupRunning"), async () =>
        {
            var scope = CurrentCleanupScope;
            var scopeName = CurrentCleanupScopeName;
            var preview = await _services.Repository.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick, scope);
            if (preview.UpdateCount == 0)
            {
                await LoadLinkCleanupSummaryAsync();
                SetStatus(preview.TotalCount > 0
                    ? _loc.Format("LinkCleanupAllConflictsFormat", preview.ConflictCount)
                    : _loc.Get("LinkCleanupNoCandidates"));
                return;
            }

            if (ConfirmAsync is not null &&
                !await ConfirmAsync(
                    _loc.Get("LinkCleanupQuickConfirmTitle"),
                    _loc.Format("LinkCleanupQuickConfirmMessageFormat", scopeName, preview.UpdateCount, preview.ConflictCount)))
            {
                return;
            }

            await _services.Backup.CreateSafetySnapshotAsync(_loc.Get("SnapshotLabelBeforeCleanup"), "auto-cleanup");
            var result = await _services.Repository.ApplyLinkCleanupAsync(LinkCleanupPresets.Quick, scope);
            await LoadLinkCleanupSummaryAsync();
            await LoadStatsAsync();
            await LoadCleanupGroupsAsync();
            await LoadSnapshotsAsync();
            await LoadTrashAsync();
            SetStatus(_loc.Format("LinkCleanupAppliedFormat", result.Updated, result.SkippedConflicts));
            if (result.Updated > 0)
                LibraryChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    [RelayCommand]
    private async Task OpenDeepCleanAsync()
    {
        if (IsBusy || OpenDeepCleanHandler is null)
            return;

        var changed = await OpenDeepCleanHandler(CurrentCleanupScope);
        await RunBusyAsync(_loc.Get("ManagerLoading"), async () =>
        {
            await LoadLinkCleanupSummaryAsync();
            if (!changed)
                return;
            await LoadStatsAsync();
            await LoadCleanupGroupsAsync();
            await LoadSnapshotsAsync();
            await LoadTrashAsync();
        });
        if (changed)
        {
            SetStatus(_loc.Get("LinkCleanupDeepApplied"));
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---------------------------------------------------------------------
    // Trash (soft delete)
    // ---------------------------------------------------------------------

    private async Task LoadTrashAsync()
    {
        var deletedLinks = await _services.Repository.GetDeletedLinksAsync();
        var deletedFolders = await _services.Repository.GetDeletedFoldersAsync();
        var deletedFolderIds = deletedFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);

        // Only show folder roots (a deleted child whose parent is deleted is restored with it) and
        // links whose folder is not itself in the trash.
        var folderRoots = deletedFolders
            .Where(f => string.IsNullOrEmpty(f.ParentId) || !deletedFolderIds.Contains(f.ParentId))
            .OrderByDescending(f => f.DeletedAtUtc)
            .ThenBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var visibleLinks = deletedLinks
            .Where(l => string.IsNullOrEmpty(l.FolderId) || !deletedFolderIds.Contains(l.FolderId))
            .ToList();

        DeletedFolders.Clear();
        foreach (var folder in folderRoots)
        {
            DeletedFolders.Add(new TrashFolderItemViewModel(
                folder,
                _loc,
                RestoreDeletedFolderAsync,
                PurgeDeletedFolderAsync));
        }

        DeletedLinks.Clear();
        foreach (var link in visibleLinks)
        {
            DeletedLinks.Add(new TrashLinkItemViewModel(
                link,
                _loc,
                RestoreDeletedLinkAsync,
                PurgeDeletedLinkAsync));
        }

        OnPropertyChanged(nameof(HasDeletedLinks));
        OnPropertyChanged(nameof(HasDeletedFolders));
        OnPropertyChanged(nameof(HasNoTrashItems));
    }

    private async Task RestoreDeletedLinkAsync(string id)
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerRestoring"), async () =>
        {
            var result = await _services.Repository.RestoreLinksAsync([id]);
            await LoadTrashAsync();
            if (result.Restored > 0)
            {
                SetStatus(_loc.Get("TrashRestoreLinkSuccess"));
                LibraryChanged?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                SetStatus(_loc.Get("TrashRestoreLinkSkipped"), isError: true);
            }
        });
    }

    private async Task PurgeDeletedLinkAsync(string id)
    {
        if (IsBusy)
            return;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(_loc.Get("TrashPurgeConfirmTitle"), _loc.Get("TrashPurgeLinkConfirmMessage")))
        {
            return;
        }

        await RunBusyAsync(_loc.Get("ManagerDeleting"), async () =>
        {
            await _services.Repository.PurgeLinkAsync(id);
            await LoadTrashAsync();
            SetStatus(_loc.Get("TrashPurgedMessage"));
        });
    }

    private async Task RestoreDeletedFolderAsync(string id)
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerRestoring"), async () =>
        {
            try
            {
                var result = await _services.Repository.RestoreFolderAsync(id);
                await LoadTrashAsync();
                await LoadCleanupGroupsAsync();
                SetStatus(result.LinksSkipped > 0
                    ? _loc.Format("TrashRestoreFolderSkippedFormat", result.FoldersRestored, result.LinksRestored, result.LinksSkipped)
                    : _loc.Format("TrashRestoreFolderSuccessFormat", result.FoldersRestored, result.LinksRestored));
                if (result.FoldersRestored > 0 || result.LinksRestored > 0)
                    LibraryChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (InvalidOperationException ex) when (ex.Message == "DUPLICATE_FOLDER")
            {
                SetStatus(_loc.Get("FolderDuplicateError"), isError: true);
            }
        });
    }

    private async Task PurgeDeletedFolderAsync(string id)
    {
        if (IsBusy)
            return;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(_loc.Get("TrashPurgeConfirmTitle"), _loc.Get("TrashPurgeFolderConfirmMessage")))
        {
            return;
        }

        await RunBusyAsync(_loc.Get("ManagerDeleting"), async () =>
        {
            await _services.Repository.PurgeFolderAsync(id);
            await LoadTrashAsync();
            SetStatus(_loc.Get("TrashPurgedMessage"));
        });
    }

    [RelayCommand]
    private async Task CompactAsync()
    {
        if (IsBusy)
            return;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(_loc.Get("TrashCompactConfirmTitle"), _loc.Get("TrashCompactConfirmMessage")))
        {
            return;
        }

        await RunBusyAsync(_loc.Get("ManagerCompacting"), async () =>
        {
            var result = await _services.Repository.CompactAsync();
            await LoadTrashAsync();
            await LoadCleanupGroupsAsync();
            await LoadSnapshotsAsync();
            SetStatus(_loc.Format(
                "TrashCompactSuccessFormat",
                result.LinksPurged,
                result.FoldersPurged,
                result.TagsPurged,
                FormatSize(result.SizeBeforeBytes),
                FormatSize(result.SizeAfterBytes)));
            if (result.LinksPurged > 0 || result.FoldersPurged > 0)
                LibraryChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    // ---------------------------------------------------------------------
    // Import tracking history
    // ---------------------------------------------------------------------

    private async Task LoadImportsAsync()
    {
        var runs = await _services.Repository.GetImportRunsAsync(limit: 100);
        ImportRuns.Clear();
        foreach (var run in runs)
            ImportRuns.Add(new ImportRunItemViewModel(run, _loc, UndoImportRunAsync));
        OnPropertyChanged(nameof(HasImportRuns));
        OnPropertyChanged(nameof(HasNoImportRuns));
    }

    private async Task UndoImportRunAsync(string runId)
    {
        if (IsBusy)
            return;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(_loc.Get("ImportRunUndoConfirmTitle"), _loc.Get("ImportRunUndoConfirmMessage")))
        {
            return;
        }

        await RunBusyAsync(_loc.Get("ManagerUndoingImport"), async () =>
        {
            var result = await _services.Repository.UndoImportRunAsync(runId);
            await LoadImportsAsync();
            await LoadStatsAsync();
            await LoadCleanupGroupsAsync();
            await LoadSnapshotsAsync();
            if (result.AlreadyUndone)
            {
                SetStatus(_loc.Get("ImportRunUndoAlready"));
                return;
            }
            SetStatus(_loc.Format("ImportRunUndoSuccessFormat", result.LinksRemoved, result.FoldersRemoved));
            if (result.LinksRemoved > 0 || result.FoldersRemoved > 0)
                LibraryChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    // ---------------------------------------------------------------------
    // Remote link sync sources
    // ---------------------------------------------------------------------

    private async Task LoadSyncSourcesAsync()
    {
        var sources = await _services.Repository.GetSyncSourcesAsync();
        SyncSources.Clear();
        foreach (var source in sources)
        {
            SyncSources.Add(new SyncSourceItemViewModel(
                source,
                _loc,
                BrowseSyncSourceAsync,
                SyncSourceNowAsync,
                EditSyncSourceAsync,
                DeleteSyncSourceAsync));
        }
        OnPropertyChanged(nameof(HasSyncSources));
        OnPropertyChanged(nameof(HasNoSyncSources));
        OnPropertyChanged(nameof(HasAnySyncSources));
    }

    [RelayCommand]
    private async Task AddSyncSourceAsync()
    {
        if (IsBusy || AddSyncSourceHandler is null)
            return;
        var saved = await AddSyncSourceHandler();
        if (!saved)
            return;
        await RunBusyAsync(_loc.Get("ManagerLoading"), LoadSyncSourcesAsync);
        SetStatus(_loc.Get("SyncSourceSaved"));
    }

    [RelayCommand]
    private async Task SyncAllSourcesAsync()
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("ManagerSyncingSources"), async () =>
        {
            var sources = await _services.Repository.GetSyncSourcesAsync();
            var succeeded = 0;
            var failed = 0;
            var newCount = 0;
            foreach (var source in sources)
            {
                try
                {
                    var result = await _services.Sync.SyncSourceAsync(source.Id, _services.Settings.GitHubToken);
                    succeeded++;
                    newCount += result.NewCount;
                }
                catch (Exception)
                {
                    failed++;
                }
            }
            await LoadSyncSourcesAsync();
            SetStatus(_loc.Format("SyncSourcesSyncAllDoneFormat", succeeded, failed, newCount), isError: failed > 0 && succeeded == 0);
        });
    }

    private async Task BrowseSyncSourceAsync(SyncSourceItemViewModel item)
    {
        if (IsBusy || OpenSyncBrowserHandler is null)
            return;
        var libraryChanged = await OpenSyncBrowserHandler(item.Id);
        await RunBusyAsync(_loc.Get("ManagerLoading"), async () =>
        {
            await LoadSyncSourcesAsync();
            if (!libraryChanged)
                return;
            await LoadStatsAsync();
            await LoadCleanupGroupsAsync();
            await LoadSnapshotsAsync();
            await LoadTrashAsync();
        });
        if (libraryChanged)
            LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task EditSyncSourceAsync(SyncSourceItemViewModel item)
    {
        if (IsBusy || EditSyncSourceHandler is null)
            return;
        var saved = await EditSyncSourceHandler(item.Id);
        if (!saved)
            return;
        await RunBusyAsync(_loc.Get("ManagerLoading"), LoadSyncSourcesAsync);
        SetStatus(_loc.Get("SyncSourceSaved"));
    }

    private async Task SyncSourceNowAsync(SyncSourceItemViewModel item)
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Format("SyncSourceSyncingFormat", item.Name), async () =>
        {
            try
            {
                var result = await _services.Sync.SyncSourceAsync(item.Id, _services.Settings.GitHubToken);
                await LoadSyncSourcesAsync();
                SetStatus(_loc.Format("SyncSourceSyncSuccessFormat", result.SourceName, result.Total, result.NewCount, result.RemovedCount));
            }
            catch (Exception ex)
            {
                await LoadSyncSourcesAsync();
                SetStatus(_loc.Format("SyncSourceSyncFailedFormat", ex.Message), isError: true);
            }
        });
    }

    private async Task DeleteSyncSourceAsync(SyncSourceItemViewModel item)
    {
        if (IsBusy)
            return;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(
                _loc.Get("SyncSourceDeleteConfirmTitle"),
                _loc.Format("SyncSourceDeleteConfirmMessageFormat", item.Name)))
        {
            return;
        }
        await RunBusyAsync(_loc.Get("ManagerDeleting"), async () =>
        {
            await _services.Repository.DeleteSyncSourceAsync(item.Id);
            await LoadSyncSourcesAsync();
            SetStatus(_loc.Get("SyncSourceDeleted"));
        });
    }

    // ---------------------------------------------------------------------
    // Cross-platform folder / Samba library sync
    // ---------------------------------------------------------------------

    private async Task LoadFolderSyncSettingsAsync()
    {
        var settings = _services.Settings;
        var kind = LibrarySyncTargetKinds.Normalize(settings.LibrarySyncKind);
        SelectedFolderSyncKind = FolderSyncKinds.FirstOrDefault(k => k.Kind == kind) ?? FolderSyncKinds[0];
        FolderSyncPath = settings.LibrarySyncPath ?? string.Empty;
        FolderSyncSmbDomain = settings.LibrarySyncSmbDomain ?? string.Empty;
        FolderSyncSmbUsername = settings.LibrarySyncSmbUsername ?? string.Empty;
        FolderSyncSmbPassword = settings.LibrarySyncSmbPassword ?? string.Empty;
        FolderSyncMarkerText = _loc.Format("FolderSyncMarkerTextFormat", LibrarySyncService.MarkerFileName, LibrarySyncService.LibraryFileName);
        await LoadFolderSyncStateAsync();
    }

    private async Task LoadFolderSyncStateAsync()
    {
        var state = await _services.LibrarySync.LoadStateAsync();
        FolderSyncHasState = state.SyncVersion > 0;
        FolderSyncVersionText = state.SyncVersion > 0
            ? _loc.Format("FolderSyncVersionBadgeFormat", state.SyncVersion)
            : _loc.Get("FolderSyncVersionNone");
        FolderSyncTargetText = string.IsNullOrWhiteSpace(FolderSyncPath)
            ? _loc.Get("FolderSyncNotConfigured")
            : _loc.Format("FolderSyncTargetFormat", FolderSyncPath.Trim());
        FolderSyncLastSyncText = state.LastSyncAtUtc is { } lastSync
            ? _loc.Format("FolderSyncLastSyncFormat", lastSync.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
            : _loc.Get("FolderSyncNeverSynced");
        FolderSyncDeviceText = string.IsNullOrWhiteSpace(state.LastRemoteDeviceName) ||
                               string.Equals(state.LastRemoteDeviceName, state.DeviceName, StringComparison.OrdinalIgnoreCase)
            ? _loc.Format("FolderSyncDeviceLocalFormat", state.DeviceName)
            : _loc.Format("FolderSyncDeviceBothFormat", state.DeviceName, state.LastRemoteDeviceName);
        FolderSyncCountsText = state.SyncVersion > 0
            ? _loc.Format("FolderSyncCountsFormat", state.LastLinkCount, state.LastFolderCount, state.LastVirtualFolderCount)
            : string.Empty;
        if (!string.IsNullOrWhiteSpace(state.LastError))
            FolderSyncStateText = _loc.Format("FolderSyncLastErrorFormat", state.LastError);
        else
            FolderSyncStateText = state.LastAction switch
            {
                nameof(LibrarySyncAction.Initialized) => _loc.Get("FolderSyncActionInitialized"),
                nameof(LibrarySyncAction.Pushed) => _loc.Get("FolderSyncActionPushed"),
                nameof(LibrarySyncAction.Pulled) => _loc.Get("FolderSyncActionPulled"),
                nameof(LibrarySyncAction.Merged) => _loc.Get("FolderSyncActionMerged"),
                nameof(LibrarySyncAction.UpToDate) => _loc.Get("FolderSyncActionUpToDate"),
                _ => _loc.Get("FolderSyncStateNotSynced"),
            };
    }

    private LibrarySyncTargetConfig? SaveFolderSyncSettings()
    {
        var path = FolderSyncPath.Trim();
        if (path.Length == 0)
        {
            SetFolderSyncStatus(_loc.Get("FolderSyncConfigInvalid"), isError: true);
            return null;
        }
        var kind = SelectedFolderSyncKind.Kind;
        var domain = FolderSyncSmbDomain.Trim();
        var username = FolderSyncSmbUsername.Trim();
        var password = FolderSyncSmbPassword;
        _services.UpdateSettings(s =>
        {
            s.LibrarySyncKind = kind;
            s.LibrarySyncPath = path;
            s.LibrarySyncSmbDomain = domain;
            s.LibrarySyncSmbUsername = username;
            s.LibrarySyncSmbPassword = password;
        });
        return new LibrarySyncTargetConfig(kind, path, domain, username, password);
    }

    private void SetFolderSyncStatus(string message, bool isError)
    {
        FolderSyncStatusMessage = message;
        FolderSyncStatusIsError = isError;
    }

    private string FormatFolderSyncError(Exception ex)
    {
        if (ex is LibrarySyncException syncError)
        {
            var key = syncError.Code switch
            {
                LibrarySyncErrorCodes.InvalidTarget => "FolderSyncErrInvalidTarget",
                LibrarySyncErrorCodes.FolderUnavailable => "FolderSyncErrFolderUnavailable",
                LibrarySyncErrorCodes.SmbInvalidAddress => "FolderSyncErrSmbInvalidAddress",
                LibrarySyncErrorCodes.SmbConnectFailed => "FolderSyncErrSmbConnectFailed",
                LibrarySyncErrorCodes.SmbLoginFailed => "FolderSyncErrSmbLoginFailed",
                LibrarySyncErrorCodes.SmbShareFailed => "FolderSyncErrSmbShareFailed",
                LibrarySyncErrorCodes.SmbIoFailed => "FolderSyncErrSmbIoFailed",
                LibrarySyncErrorCodes.MissingMarker => "FolderSyncErrMissingMarker",
                LibrarySyncErrorCodes.MissingLibrary => "FolderSyncErrMissingLibrary",
                LibrarySyncErrorCodes.UnsupportedMarker => "FolderSyncErrUnsupportedMarker",
                LibrarySyncErrorCodes.UnsupportedLibrary => "FolderSyncErrUnsupportedLibrary",
                LibrarySyncErrorCodes.CorruptLibrary => "FolderSyncErrCorruptLibrary",
                _ => "FolderSyncErrGeneric",
            };
            var summary = _loc.Get(key);
            return string.IsNullOrWhiteSpace(syncError.Message)
                ? summary
                : _loc.Format("FolderSyncErrorDetailFormat", summary, syncError.Message);
        }
        return _loc.Format("FolderSyncErrGeneric", ex.Message);
    }

    [RelayCommand]
    private async Task SelectFolderSyncPathAsync()
    {
        if (PickFolderSyncPathHandler is null)
            return;
        var path = await PickFolderSyncPathHandler();
        if (!string.IsNullOrWhiteSpace(path))
            FolderSyncPath = path;
    }

    [RelayCommand]
    private async Task SaveFolderSyncConfigAsync()
    {
        if (SaveFolderSyncSettings() is null)
            return;
        await LoadFolderSyncStateAsync();
        SetFolderSyncStatus(_loc.Get("FolderSyncSaved"), isError: false);
        SetStatus(_loc.Get("FolderSyncSaved"));
    }

    [RelayCommand]
    private Task TestFolderSyncAsync() => ProbeFolderSyncAsync(isRefresh: false);

    [RelayCommand]
    private Task RefreshFolderSyncAsync() => ProbeFolderSyncAsync(isRefresh: true);

    private async Task ProbeFolderSyncAsync(bool isRefresh)
    {
        if (IsBusy)
            return;
        var config = SaveFolderSyncSettings();
        if (config is null)
            return;
        await RunBusyAsync(_loc.Get(isRefresh ? "FolderSyncRefreshing" : "FolderSyncTesting"), async () =>
        {
            try
            {
                var probe = await _services.LibrarySync.ProbeAsync(config);
                string message;
                if (!probe.HasMarker)
                {
                    message = _loc.Get(isRefresh ? "FolderSyncRefreshedNoMarker" : "FolderSyncTestNoMarker");
                }
                else
                {
                    var marker = probe.Marker!;
                    var state = probe.LocalMatchesRemote
                        ? _loc.Get("FolderSyncTestSameContent")
                        : _loc.Get("FolderSyncTestDifferentContent");
                    var pathSummary = _loc.Format(
                        "FolderSyncTestConnectedFormat",
                        marker.SyncVersion,
                        marker.LinkCount,
                        marker.FolderCount,
                        marker.DeviceName);
                    message = pathSummary + " " + state;
                    if (isRefresh)
                        message = _loc.Format("FolderSyncRefreshedFormat", message);
                }
                SetFolderSyncStatus(message, isError: false);
                SetStatus(message);
                await LoadFolderSyncStateAsync();
            }
            catch (Exception ex)
            {
                var message = FormatFolderSyncError(ex);
                SetFolderSyncStatus(message, isError: true);
                SetStatus(message, isError: true);
                await LoadFolderSyncStateAsync();
            }
        });
    }

    [RelayCommand]
    private async Task SyncFolderNowAsync()
    {
        if (IsBusy)
            return;
        var config = SaveFolderSyncSettings();
        if (config is null)
            return;
        await RunBusyAsync(_loc.Get("FolderSyncSyncing"), async () =>
        {
            try
            {
                var result = await _services.LibrarySync.SyncAsync(config);
                var changes = result.Changes;
                var message = result.Action switch
                {
                    LibrarySyncAction.Initialized => _loc.Format("FolderSyncDoneInitializedFormat", result.SyncVersion, result.LinkCount),
                    LibrarySyncAction.UpToDate => _loc.Format("FolderSyncDoneUpToDateFormat", result.SyncVersion, result.LinkCount),
                    LibrarySyncAction.Pushed => _loc.Format("FolderSyncDonePushedFormat", result.SyncVersion, result.LinkCount),
                    LibrarySyncAction.Pulled => _loc.Format(
                        "FolderSyncDonePulledFormat",
                        result.SyncVersion,
                        result.LinkCount,
                        changes.LinksAdded,
                        changes.LinksUpdated,
                        changes.LinksRemoved),
                    _ => _loc.Format(
                        "FolderSyncDoneMergedFormat",
                        result.SyncVersion,
                        result.LinkCount,
                        changes.LinksAdded,
                        changes.LinksUpdated,
                        changes.LinksRemoved,
                        result.Conflicts),
                };
                await LoadFolderSyncStateAsync();
                await LoadStatsAsync();
                await LoadSnapshotsAsync();
                await LoadCleanupGroupsAsync();
                await LoadLinkCleanupScopeOptionsAsync();
                await LoadLinkCleanupSummaryAsync();
                await LoadTrashAsync();
                SetFolderSyncStatus(message, isError: false);
                SetStatus(message);
                if (result.RestoredLocal)
                    LibraryChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                var message = FormatFolderSyncError(ex);
                SetFolderSyncStatus(message, isError: true);
                SetStatus(message, isError: true);
                await LoadFolderSyncStateAsync();
            }
        });
    }

    // ---------------------------------------------------------------------
    // Shared helpers
    // ---------------------------------------------------------------------

    private async Task RunBusyAsync(string busyText, Func<Task> action)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        BusyText = busyText;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            SetStatus(_loc.Format("ManagerOperationFailedFormat", ex.Message), isError: true);
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }

    private static string FormatTime(DateTimeOffset value)
        => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024)
            return (bytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= 1024)
            return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}
