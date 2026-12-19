using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>Backup/time-slice snapshots and quick group deletion for the whole library.</summary>
public sealed partial class LibraryManagerViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private string _selectedTab = "backup";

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
    }

    /// <summary>Set by the window to ask for a save path; receives the suggested file name.</summary>
    public Func<string, Task<string?>>? PickBackupExportPath { get; set; }
    public Func<string, Task<string?>>? PickHtmlExportPath { get; set; }
    public Func<Task<string?>>? PickBackupImportPath { get; set; }
    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

    /// <summary>Raised after a restore or deletion actually changes library contents.</summary>
    public event EventHandler? LibraryChanged;

    public ObservableCollection<SnapshotItemViewModel> Snapshots { get; } = [];
    public ObservableCollection<CleanupGroupViewModel> CleanupGroups { get; } = [];
    public IReadOnlyList<CleanupModeOption> CleanupModes { get; }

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

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasSnapshots => Snapshots.Count > 0;
    public bool HasNoSnapshots => Snapshots.Count == 0;
    public bool HasCleanupGroups => CleanupGroups.Count > 0;
    public bool HasNoCleanupGroups => CleanupGroups.Count == 0;
    public string CleanupGroupCountText => _loc.Format("CleanupGroupCountFormat", CleanupGroups.Count);

    public bool IsBackupTab => _selectedTab == "backup";
    public bool IsCleanupTab => _selectedTab == "cleanup";

    public string PageTitle => _loc.Get(_selectedTab == "backup" ? "ManagerTitleBackup" : "ManagerTitleCleanup");
    public string PageSubtitle => _loc.Get(_selectedTab == "backup" ? "ManagerSubtitleBackup" : "ManagerSubtitleCleanup");
    public string PageTip => _loc.Get(_selectedTab == "backup" ? "ManagerTipBackup" : "ManagerTipCleanup");

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnSelectedCleanupModeChanged(CleanupModeOption value)
    {
        if (!_initialized)
            return;
        _ = LoadCleanupGroupsSafeAsync();
    }

    private bool _initialized;

    public async Task InitializeAsync()
    {
        _initialized = true;
        await RunBusyAsync(_loc.Get("ManagerLoading"), async () =>
        {
            await LoadSnapshotsAsync();
            await LoadCleanupGroupsAsync();
        });
    }

    [RelayCommand]
    private async Task SelectTabAsync(string tab)
    {
        if (tab is not ("backup" or "cleanup") || _selectedTab == tab)
            return;
        _selectedTab = tab;
        OnPropertyChanged(nameof(IsBackupTab));
        OnPropertyChanged(nameof(IsCleanupTab));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageSubtitle));
        OnPropertyChanged(nameof(PageTip));
        if (_selectedTab == "backup")
            await RunBusyAsync(_loc.Get("ManagerLoading"), LoadSnapshotsAsync);
        else
            await RunBusyAsync(_loc.Get("ManagerLoading"), LoadCleanupGroupsAsync);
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

            // Snapshot failure aborts the deletion so a safety copy always exists.
            await _services.Backup.CreateSafetySnapshotAsync(_loc.Get("SnapshotLabelBeforeDelete"), "auto-delete");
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
}
