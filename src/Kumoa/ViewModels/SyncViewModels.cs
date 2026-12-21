using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.ViewModels;

public sealed record SyncKindOption(string Kind, string DisplayName, string Description);
public sealed record SyncModeOption(string Mode, string DisplayName, string Description);
public sealed record SyncIntervalOption(int Hours, string DisplayName);
public sealed record SyncFolderLayoutOption(string Layout, string DisplayName, string Description);
public sealed record SyncBrowserFilterOption(string Key, string DisplayName);
public sealed record FolderSyncKindOption(string Kind, string DisplayName, string Description);

/// <summary>Row for one configured remote link-sync source in the data manager.</summary>
public sealed partial class SyncSourceItemViewModel : ObservableObject
{
    private readonly Func<SyncSourceItemViewModel, Task> _onBrowse;
    private readonly Func<SyncSourceItemViewModel, Task> _onSync;
    private readonly Func<SyncSourceItemViewModel, Task> _onEdit;
    private readonly Func<SyncSourceItemViewModel, Task> _onDelete;

    public SyncSourceItemViewModel(
        SyncSourceRecord source,
        LocalizationService loc,
        Func<SyncSourceItemViewModel, Task> onBrowse,
        Func<SyncSourceItemViewModel, Task> onSync,
        Func<SyncSourceItemViewModel, Task> onEdit,
        Func<SyncSourceItemViewModel, Task> onDelete)
    {
        Model = source;
        Id = source.Id;
        Name = source.Name;
        Kind = source.Kind;
        IsRepoKind = source.Kind == LinkSyncKinds.GitHubRepos;
        IsWeeklyKind = LinkSyncKinds.IsWeekly(source.Kind);
        KindText = loc.Get(FormatKindNameKey(source.Kind));
        Subtitle = FormatSubtitle(source, loc);
        var folderDisplay = string.IsNullOrWhiteSpace(source.TargetFolder)
            ? loc.Get("SyncSourceFolderNone")
            : source.TargetFolder;
        FolderText = loc.Format("SyncSourceFolderFormat", folderDisplay);
        if (IsWeeklyKind)
            FolderText += " · " + FormatFolderLayout(source.FolderLayout, loc);
        ModeText = source.IsAutoSync
            ? loc.Format("SyncAutoModeFormat", FormatInterval(source.IntervalHours, loc))
            : loc.Get("SyncModeManual");
        IsAuto = source.IsAutoSync;
        LastSyncText = source.LastSyncAtUtc is { } lastSync
            ? loc.Format("SyncSourceLastSyncFormat", lastSync.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
            : loc.Get("SyncSourceNeverSynced");
        LastErrorText = string.IsNullOrWhiteSpace(source.LastSyncError)
            ? string.Empty
            : loc.Format("SyncSourceLastAttemptFailedFormat", source.LastSyncError);
        HasError = LastErrorText.Length > 0;
        NewRemovedText = source.LastSyncAtUtc is not null
            ? loc.Format("SyncSourceNewRemovedFormat", source.LastSyncNewCount, source.LastSyncRemovedCount)
            : string.Empty;
        CountsText = loc.Format("SyncSourceCountsFormat", source.PendingCount, source.MergedCount, source.ItemCount);
        _onBrowse = onBrowse;
        _onSync = onSync;
        _onEdit = onEdit;
        _onDelete = onDelete;
    }

    public SyncSourceRecord Model { get; }
    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public bool IsRepoKind { get; }
    public bool IsWeeklyKind { get; }
    public bool IsVirtualFolder => true;
    public string KindText { get; }
    public string Subtitle { get; }
    public string FolderText { get; }
    public string ModeText { get; }
    public bool IsAuto { get; }
    public string LastSyncText { get; }
    public string LastErrorText { get; }
    public bool HasError { get; }
    public string NewRemovedText { get; }
    public string CountsText { get; }

    [RelayCommand]
    private Task BrowseAsync() => _onBrowse(this);

    [RelayCommand]
    private Task SyncAsync() => _onSync(this);

    [RelayCommand]
    private Task EditAsync() => _onEdit(this);

    [RelayCommand]
    private Task DeleteAsync() => _onDelete(this);

    internal static string FormatInterval(int hours, LocalizationService loc) => SyncModes.NormalizeIntervalHours(hours) switch
    {
        6 => loc.Get("SyncInterval6Hours"),
        12 => loc.Get("SyncInterval12Hours"),
        24 => loc.Get("SyncInterval24Hours"),
        72 => loc.Get("SyncInterval72Hours"),
        168 => loc.Get("SyncInterval168Hours"),
        var value => loc.Format("SyncIntervalHoursFormat", value),
    };

    internal static string FormatKindNameKey(string kind)
        => LinkSyncKinds.Normalize(kind) switch
        {
            LinkSyncKinds.GitHubRepos => "SyncKindRepos",
            LinkSyncKinds.HelloGitHubWeekly => "SyncKindHelloGitHub",
            LinkSyncKinds.RuanYifengWeekly => "SyncKindRuanyf",
            LinkSyncKinds.EryajfWeekly => "SyncKindEryajf",
            _ => "SyncKindStars",
        };

    internal static string FormatFolderLayout(string? layout, LocalizationService loc)
        => WeeklyFolderLayouts.Normalize(layout) switch
        {
            WeeklyFolderLayouts.Flat => loc.Get("SyncFolderLayoutFlat"),
            WeeklyFolderLayouts.Year => loc.Get("SyncFolderLayoutYear"),
            WeeklyFolderLayouts.Month => loc.Get("SyncFolderLayoutMonth"),
            _ => loc.Get("SyncFolderLayoutIssue"),
        };

    internal static string FormatSubtitle(SyncSourceRecord source, LocalizationService loc)
    {
        if (LinkSyncKinds.IsWeekly(source.Kind))
        {
            var text = loc.Get(LinkSyncKinds.Normalize(source.Kind) switch
            {
                LinkSyncKinds.RuanYifengWeekly => "SyncSourceSubtitleRuanyf",
                LinkSyncKinds.EryajfWeekly => "SyncSourceSubtitleEryajf",
                _ => "SyncSourceSubtitleHelloGitHub",
            });
            if (source.OnlyGitHubRepos)
                text += " · " + loc.Get("SyncOnlyGitHubSuffix");
            return text;
        }

        var isRepos = source.Kind == LinkSyncKinds.GitHubRepos;
        var ownerDisplay = string.IsNullOrWhiteSpace(source.Owner)
            ? loc.Get("SyncOwnerCurrentAccount")
            : source.Owner;
        return loc.Format(isRepos ? "SyncSourceSubtitleReposFormat" : "SyncSourceSubtitleStarsFormat", ownerDisplay);
    }
}

/// <summary>Fields and validation for the add / edit sync source dialog.</summary>
public sealed partial class SyncSourceEditorViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private readonly SyncSourceRecord? _existing;

    public SyncSourceEditorViewModel(AppServices services, SyncSourceRecord? existing)
    {
        _services = services;
        _loc = services.Localization;
        _existing = existing;

        Kinds =
        [
            new SyncKindOption(LinkSyncKinds.GitHubStars, _loc.Get("SyncKindStars"), _loc.Get("SyncKindStarsDesc")),
            new SyncKindOption(LinkSyncKinds.GitHubRepos, _loc.Get("SyncKindRepos"), _loc.Get("SyncKindReposDesc")),
            new SyncKindOption(LinkSyncKinds.HelloGitHubWeekly, _loc.Get("SyncKindHelloGitHub"), _loc.Get("SyncKindHelloGitHubDesc")),
            new SyncKindOption(LinkSyncKinds.RuanYifengWeekly, _loc.Get("SyncKindRuanyf"), _loc.Get("SyncKindRuanyfDesc")),
            new SyncKindOption(LinkSyncKinds.EryajfWeekly, _loc.Get("SyncKindEryajf"), _loc.Get("SyncKindEryajfDesc")),
        ];
        FolderLayouts =
        [
            new SyncFolderLayoutOption(WeeklyFolderLayouts.Issue, _loc.Get("SyncFolderLayoutIssue"), _loc.Get("SyncFolderLayoutIssueDesc")),
            new SyncFolderLayoutOption(WeeklyFolderLayouts.Year, _loc.Get("SyncFolderLayoutYear"), _loc.Get("SyncFolderLayoutYearDesc")),
            new SyncFolderLayoutOption(WeeklyFolderLayouts.Month, _loc.Get("SyncFolderLayoutMonth"), _loc.Get("SyncFolderLayoutMonthDesc")),
            new SyncFolderLayoutOption(WeeklyFolderLayouts.Flat, _loc.Get("SyncFolderLayoutFlat"), _loc.Get("SyncFolderLayoutFlatDesc")),
        ];
        Modes =
        [
            new SyncModeOption(SyncModes.Manual, _loc.Get("SyncModeManual"), _loc.Get("SyncModeManualDesc")),
            new SyncModeOption(SyncModes.Auto, _loc.Get("SyncModeAuto"), _loc.Get("SyncModeAutoDesc")),
        ];
        Intervals = SyncModes.IntervalHoursOptions
            .Select(hours => new SyncIntervalOption(hours, SyncSourceItemViewModel.FormatInterval(hours, _loc)))
            .ToList();

        if (existing is not null)
        {
            SelectedKind = Kinds.FirstOrDefault(k => k.Kind == LinkSyncKinds.Normalize(existing.Kind)) ?? Kinds[0];
            SelectedMode = Modes.FirstOrDefault(m => m.Mode == SyncModes.Normalize(existing.SyncMode)) ?? Modes[0];
            SelectedInterval = Intervals.FirstOrDefault(i => i.Hours == SyncModes.NormalizeIntervalHours(existing.IntervalHours))
                               ?? Intervals.FirstOrDefault(i => i.Hours == 24)
                               ?? Intervals[0];
            Name = existing.Name;
            Owner = existing.Owner;
            TargetFolder = existing.TargetFolder;
            IncludeForks = existing.IncludeForks;
            OnlyGitHubRepos = existing.OnlyGitHubRepos;
            SelectedFolderLayout = FolderLayouts.FirstOrDefault(o =>
                                      o.Layout == WeeklyFolderLayouts.Normalize(existing.FolderLayout))
                                  ?? FolderLayouts[0];
        }
        else
        {
            SelectedKind = Kinds[0];
            SelectedMode = Modes[0];
            SelectedInterval = Intervals.FirstOrDefault(i => i.Hours == 24) ?? Intervals[0];
            SelectedFolderLayout = FolderLayouts[0];
            TargetFolder = DefaultFolderFor(SelectedKind.Kind);
        }

        HeaderTitle = _loc.Get(existing is null ? "SyncEditorAddTitle" : "SyncEditorEditTitle");
        HeaderSubtitle = _loc.Get(existing is null ? "SyncEditorSubtitleAdd" : "SyncEditorSubtitleEdit");
        UpdateDefaultState();
    }

    public IReadOnlyList<SyncKindOption> Kinds { get; }
    public IReadOnlyList<SyncModeOption> Modes { get; }
    public IReadOnlyList<SyncIntervalOption> Intervals { get; }
    public IReadOnlyList<SyncFolderLayoutOption> FolderLayouts { get; }

    public string HeaderTitle { get; }
    public string HeaderSubtitle { get; }
    public bool IsEdit => _existing is not null;
    public bool KindLocked => IsEdit;
    public string NamePlaceholder => IsWeeklyKind
        ? DefaultNameFor(SelectedKind.Kind, string.Empty, includeOwner: false)
        : DefaultNameFor(SelectedKind.Kind, GitHubOwnerNames.Normalize(Owner), includeOwner: true);

    [ObservableProperty]
    public partial SyncKindOption SelectedKind { get; set; }

    [ObservableProperty]
    public partial SyncModeOption SelectedMode { get; set; }

    [ObservableProperty]
    public partial SyncIntervalOption SelectedInterval { get; set; }

    [ObservableProperty]
    public partial SyncFolderLayoutOption SelectedFolderLayout { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Owner { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TargetFolder { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IncludeForks { get; set; }

    [ObservableProperty]
    public partial bool OnlyGitHubRepos { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool IsAutoMode => SelectedMode.Mode == SyncModes.Auto;
    public bool IsManualMode => !IsAutoMode;
    public bool IsWeeklyKind => LinkSyncKinds.IsWeekly(SelectedKind.Kind);
    public bool IsGitHubKind => !IsWeeklyKind;
    public bool IsRepoKind => SelectedKind.Kind == LinkSyncKinds.GitHubRepos;
    public bool IsStarsKind => SelectedKind.Kind == LinkSyncKinds.GitHubStars;
    public string? SavedSourceId { get; private set; }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnOwnerChanged(string value) => OnPropertyChanged(nameof(NamePlaceholder));

    partial void OnSelectedKindChanged(SyncKindOption value)
    {
        if (!IsEdit)
        {
            var isAnyDefaultFolder = string.IsNullOrWhiteSpace(TargetFolder) ||
                                     Kinds.Any(k => string.Equals(
                                         TargetFolder.Trim(),
                                         DefaultFolderFor(k.Kind),
                                         StringComparison.OrdinalIgnoreCase));
            if (isAnyDefaultFolder)
                TargetFolder = DefaultFolderFor(value.Kind);
        }
        OnPropertyChanged(nameof(IsWeeklyKind));
        OnPropertyChanged(nameof(IsGitHubKind));
        OnPropertyChanged(nameof(IsRepoKind));
        OnPropertyChanged(nameof(IsStarsKind));
        OnPropertyChanged(nameof(NamePlaceholder));
    }

    partial void OnSelectedModeChanged(SyncModeOption value)
    {
        OnPropertyChanged(nameof(IsAutoMode));
        OnPropertyChanged(nameof(IsManualMode));
    }

    private void UpdateDefaultState()
    {
        OnPropertyChanged(nameof(IsWeeklyKind));
        OnPropertyChanged(nameof(IsGitHubKind));
        OnPropertyChanged(nameof(IsRepoKind));
        OnPropertyChanged(nameof(IsStarsKind));
        OnPropertyChanged(nameof(IsAutoMode));
        OnPropertyChanged(nameof(IsManualMode));
        OnPropertyChanged(nameof(NamePlaceholder));
    }

    public async Task<bool> SaveAsync()
    {
        ErrorMessage = string.Empty;
        var kind = _existing is null ? SelectedKind.Kind : LinkSyncKinds.Normalize(_existing.Kind);
        var isWeekly = LinkSyncKinds.IsWeekly(kind);
        var owner = isWeekly ? string.Empty : GitHubOwnerNames.Normalize(Owner);
        if (!isWeekly)
        {
            if (!GitHubOwnerNames.IsValid(owner))
            {
                ErrorMessage = _loc.Get("SyncSourceOwnerInvalid");
                return false;
            }
            if (owner.Length == 0 && string.IsNullOrWhiteSpace(_services.Settings.GitHubToken))
            {
                ErrorMessage = _loc.Get("SyncSourceOwnerRequired");
                return false;
            }
        }

        var name = Name.Trim();
        if (name.Length == 0)
            name = DefaultNameFor(kind, owner, includeOwner: true);
        var record = new SyncSourceRecord
        {
            Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
            Name = name,
            Kind = kind,
            Owner = owner,
            TargetFolder = TargetFolder.Trim(),
            SyncMode = SelectedMode.Mode,
            IntervalHours = SyncModes.NormalizeIntervalHours(SelectedInterval.Hours),
            IncludeForks = !isWeekly && IncludeForks,
            OnlyGitHubRepos = isWeekly && OnlyGitHubRepos,
            FolderLayout = isWeekly ? WeeklyFolderLayouts.Normalize(SelectedFolderLayout.Layout) : WeeklyFolderLayouts.Flat,
        };

        try
        {
            if (_existing is null)
                await _services.Repository.CreateSyncSourceAsync(record);
            else
                await _services.Repository.UpdateSyncSourceAsync(record);
            SavedSourceId = record.Id;
            return true;
        }
        catch (InvalidOperationException ex) when (ex.Message == "DUPLICATE_SYNC_SOURCE")
        {
            ErrorMessage = _loc.Get("SyncSourceDuplicateError");
            return false;
        }
        catch (Exception ex)
        {
            ErrorMessage = _loc.Format("SyncSourceSaveFailedFormat", ex.Message);
            return false;
        }
    }

    private string DefaultNameFor(string kind, string owner, bool includeOwner)
    {
        if (kind == LinkSyncKinds.HelloGitHubWeekly)
            return _loc.Get("SyncDefaultNameHelloGitHub");
        if (kind == LinkSyncKinds.RuanYifengWeekly)
            return _loc.Get("SyncDefaultNameRuanyf");
        if (kind == LinkSyncKinds.EryajfWeekly)
            return _loc.Get("SyncDefaultNameEryajf");
        var isRepos = kind == LinkSyncKinds.GitHubRepos;
        if (includeOwner && owner.Length > 0)
            return _loc.Format(isRepos ? "SyncDefaultNameReposFormat" : "SyncDefaultNameStarsFormat", owner);
        return _loc.Get(isRepos ? "SyncDefaultNameReposAccount" : "SyncDefaultNameStarsAccount");
    }

    private string DefaultFolderFor(string kind)
        => kind switch
        {
            LinkSyncKinds.GitHubRepos => "GitHub Repos",
            LinkSyncKinds.HelloGitHubWeekly => _loc.Get("SyncDefaultFolderHelloGitHub"),
            LinkSyncKinds.RuanYifengWeekly => _loc.Get("SyncDefaultFolderRuanyf"),
            LinkSyncKinds.EryajfWeekly => _loc.Get("SyncDefaultFolderEryajf"),
            _ => "GitHub Stars",
        };
}

/// <summary>One staged link row in the sync browser window.</summary>
public sealed partial class SyncBrowserItemViewModel : ObservableObject
{
    private readonly Action<SyncBrowserItemViewModel> _checkedChanged;

    public SyncBrowserItemViewModel(
        SyncItemRecord item,
        LocalizationService loc,
        Action<SyncBrowserItemViewModel> checkedChanged)
    {
        Model = item;
        _checkedChanged = checkedChanged;
        Id = item.Id;
        Title = string.IsNullOrWhiteSpace(item.FullName)
            ? (string.IsNullOrWhiteSpace(item.Title) ? item.Url : item.Title)
            : item.FullName;
        Url = item.Url;
        DisplayUrl = UrlNormalizer.GetDisplayUrl(item.Url, 96);
        Description = item.Description;
        HasDescription = !string.IsNullOrWhiteSpace(item.Description);
        IsInSource = item.IsInSource;
        IsMergedItem = item.IsMerged;
        IsExistingItem = item.IsInSource && !item.IsMerged && !string.IsNullOrWhiteSpace(item.ExistingLinkId);
        IsPendingItem = item.IsInSource && !item.IsMerged && string.IsNullOrWhiteSpace(item.ExistingLinkId);
        IsRemovedItem = !item.IsInSource;
        CanSelect = item.IsInSource && !item.IsMerged;
        StatusText = loc.Get(IsRemovedItem
            ? "SyncBrowserStatusRemoved"
            : IsMergedItem
                ? "SyncBrowserStatusMerged"
                : IsExistingItem
                    ? "SyncBrowserStatusInLibrary"
                    : "SyncBrowserStatusPending");

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.IssueTitle))
            metaParts.Add(item.IssueTitle.Trim());
        else if (item.IssueNumber is { } issueNumber)
            metaParts.Add("#" + issueNumber.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(item.Section))
            metaParts.Add(item.Section.Trim());
        if (item.Stars > 0)
            metaParts.Add(loc.Format("SyncBrowserStarsFormat", FormatCompact(item.Stars)));
        if (item.Forks > 0)
            metaParts.Add(loc.Format("SyncBrowserForksFormat", FormatCompact(item.Forks)));
        if (!string.IsNullOrWhiteSpace(item.Language))
            metaParts.Add(item.Language.Trim());
        if (item.Archived)
            metaParts.Add(loc.Get("SyncBrowserArchivedBadge"));
        if (item.IsFork)
            metaParts.Add(loc.Get("SyncBrowserForkBadge"));
        if (item.StarredAtUtc is { } starred)
            metaParts.Add(loc.Format("SyncBrowserStarredAtFormat", starred.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        else if (item.RemoteUpdatedAtUtc is { } updated)
            metaParts.Add(loc.Format("SyncBrowserUpdatedAtFormat", updated.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        MetaText = string.Join("  ·  ", metaParts);
        HasMeta = MetaText.Length > 0;
        TopicsText = item.Topics.Count > 0
            ? loc.Format("SyncBrowserTopicsFormat", string.Join("  ", item.Topics.Take(5).Select(t => "#" + t)))
            : string.Empty;
        HasTopics = TopicsText.Length > 0;
    }

    public SyncItemRecord Model { get; }
    public string Id { get; }
    public string Title { get; }
    public string Url { get; }
    public string DisplayUrl { get; }
    public string Description { get; }
    public bool HasDescription { get; }
    public bool IsInSource { get; }
    public bool IsMergedItem { get; }
    public bool IsExistingItem { get; }
    public bool IsPendingItem { get; }
    public bool IsRemovedItem { get; }
    public bool CanSelect { get; }
    public string StatusText { get; }
    public string MetaText { get; }
    public bool HasMeta { get; }
    public string TopicsText { get; }
    public bool HasTopics { get; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => _checkedChanged(this);

    private static string FormatCompact(int value)
    {
        if (value >= 1_000_000)
            return (value / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "m";
        if (value >= 1_000)
            return (value / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "k";
        return value.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>Browse, filter and selectively merge staged links of one sync source.</summary>
public sealed partial class SyncBrowserViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private readonly List<SyncBrowserItemViewModel> _all = [];
    private SyncSourceRecord? _source;
    private string _sourceId;
    private int _loadVersion;

    public SyncBrowserViewModel(AppServices services, string sourceId, string initialName)
    {
        _services = services;
        _loc = services.Localization;
        _sourceId = sourceId;
        SourceName = initialName;
        Filters =
        [
            new SyncBrowserFilterOption("source", _loc.Get("SyncBrowserFilterSource")),
            new SyncBrowserFilterOption("pending", _loc.Get("SyncBrowserFilterPending")),
            new SyncBrowserFilterOption("inlibrary", _loc.Get("SyncBrowserFilterInLibrary")),
            new SyncBrowserFilterOption("merged", _loc.Get("SyncBrowserFilterMerged")),
            new SyncBrowserFilterOption("removed", _loc.Get("SyncBrowserFilterRemoved")),
        ];
        SelectedFilter = Filters[0];
    }

    public ObservableCollection<SyncBrowserItemViewModel> Items { get; } = [];
    public IReadOnlyList<SyncBrowserFilterOption> Filters { get; }

    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }
    public bool LibraryChanged { get; private set; }

    public string SourceId => _sourceId;
    public string WindowTitle => _loc.Format("SyncBrowserWindowTitleFormat", SourceName);
    public string SourceName { get; private set; }
    public string SourceSubtitle { get; private set; } = string.Empty;
    public string TargetFolderText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial SyncBrowserFilterOption SelectedFilter { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string BusyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    public partial string SelectedCountText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MergeSelectedText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CountText { get; set; } = string.Empty;

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasItems => Items.Count > 0;
    public bool HasNoItems => Items.Count == 0;
    public int SelectedCount { get; private set; }
    public bool CanMergeSelected => SelectedCount > 0 && !IsBusy;
    public bool CanMergeAny => !IsBusy;
    public bool HasSourcesItems => _all.Count > 0;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnSelectedFilterChanged(SyncBrowserFilterOption value) => ApplyFilter();

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanMergeSelected));
        OnPropertyChanged(nameof(CanMergeAny));
    }

    public async Task InitializeAsync(string? initialSourceId = null)
    {
        if (!string.IsNullOrWhiteSpace(initialSourceId))
            _sourceId = initialSourceId;
        await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        var version = Interlocked.Increment(ref _loadVersion);
        var source = await _services.Repository.GetSyncSourceAsync(_sourceId);
        var items = await _services.Repository.GetSyncItemsAsync(_sourceId, includeRemoved: true);
        if (version != _loadVersion)
            return;

        _source = source;
        if (source is not null)
        {
            SourceName = source.Name;
            OnPropertyChanged(nameof(SourceName));
            OnPropertyChanged(nameof(WindowTitle));
            SourceSubtitle = SyncSourceItemViewModel.FormatSubtitle(source, _loc);
            var folderDisplay = string.IsNullOrWhiteSpace(source.TargetFolder)
                ? _loc.Get("SyncSourceFolderNone")
                : source.TargetFolder;
            TargetFolderText = _loc.Format("SyncBrowserTargetFolderFormat", folderDisplay);
            if (LinkSyncKinds.IsWeekly(source.Kind))
                TargetFolderText += " · " + SyncSourceItemViewModel.FormatFolderLayout(source.FolderLayout, _loc);
            OnPropertyChanged(nameof(SourceSubtitle));
            OnPropertyChanged(nameof(TargetFolderText));
        }

        _all.Clear();
        foreach (var item in items)
            _all.Add(new SyncBrowserItemViewModel(item, _loc, OnItemCheckedChanged));
        Items.Clear();
        ApplyFilter();
        UpdateSelectionState();
    }

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        if (IsBusy)
            return;
        await RunBusyAsync(_loc.Get("SyncBrowserSyncing"), async () =>
        {
            try
            {
                var result = await _services.Sync.SyncSourceAsync(_sourceId, _services.Settings.GitHubToken);
                await ReloadAsync();
                SetStatus(_loc.Format("SyncSourceSyncSuccessFormat", result.SourceName, result.Total, result.NewCount, result.RemovedCount));
            }
            catch (Exception ex)
            {
                await ReloadAsync();
                SetStatus(_loc.Format("SyncSourceSyncFailedFormat", ex.Message), isError: true);
            }
        });
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        foreach (var item in Items)
        {
            if (item.CanSelect)
                item.IsChecked = true;
        }
        UpdateSelectionState();
    }

    [RelayCommand]
    private void DeselectAll()
    {
        foreach (var item in _all)
            item.IsChecked = false;
        UpdateSelectionState();
    }

    [RelayCommand]
    private async Task MergeSelectedAsync()
    {
        if (IsBusy)
            return;
        var ids = _all
            .Where(i => i.IsChecked && i.CanSelect)
            .Select(i => i.Id)
            .ToList();
        await MergeItemsAsync(ids);
    }

    [RelayCommand]
    private async Task MergeAllAsync()
    {
        if (IsBusy)
            return;
        var ids = _all
            .Where(i => i.CanSelect)
            .Select(i => i.Id)
            .ToList();
        await MergeItemsAsync(ids);
    }

    private async Task MergeItemsAsync(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            SetStatus(_loc.Get("SyncBrowserMergeNothing"));
            return;
        }

        if (ConfirmAsync is not null)
        {
            var folderName = string.IsNullOrWhiteSpace(_source?.TargetFolder)
                ? _loc.Get("SyncSourceFolderNone")
                : _source!.TargetFolder;
            if (_source is not null && LinkSyncKinds.IsWeekly(_source.Kind))
                folderName += " · " + SyncSourceItemViewModel.FormatFolderLayout(_source.FolderLayout, _loc);
            var confirmed = await ConfirmAsync(
                _loc.Get("SyncBrowserMergeConfirmTitle"),
                _loc.Format("SyncBrowserMergeConfirmMessageFormat", ids.Count, folderName));
            if (!confirmed)
                return;
        }

        await RunBusyAsync(_loc.Get("SyncBrowserMerging"), async () =>
        {
            await _services.Backup.CreateSafetySnapshotAsync(_loc.Get("SnapshotLabelBeforeMerge"), "auto-sync");
            var result = await _services.Repository.MergeSyncItemsAsync(_sourceId, ids);
            if (result.Added > 0 || result.Shared > 0)
                LibraryChanged = true;
            await ReloadAsync();
            SetStatus(_loc.Format("SyncBrowserMergeSuccessFormat", result.Added, result.Existing, result.Skipped));
        });
    }

    private void ApplyFilter()
    {
        IEnumerable<SyncBrowserItemViewModel> query = _all;
        var key = SelectedFilter?.Key ?? "source";
        query = key switch
        {
            "pending" => query.Where(i => i.IsPendingItem),
            "inlibrary" => query.Where(i => i.IsExistingItem),
            "merged" => query.Where(i => i.IsMergedItem),
            "removed" => query.Where(i => i.IsRemovedItem),
            _ => query.Where(i => i.IsInSource),
        };

        var search = SearchQuery.Trim();
        if (search.Length > 0)
        {
            query = query.Where(i =>
                i.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Url.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Model.IssueTitle.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Model.Section.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Model.Language.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Model.Topics.Any(t => t.Contains(search, StringComparison.OrdinalIgnoreCase)));
        }

        Items.Clear();
        foreach (var item in query)
            Items.Add(item);
        CountText = _loc.Format("SyncBrowserCountFormat", Items.Count, _all.Count);
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasNoItems));
        OnPropertyChanged(nameof(CountText));
    }

    private void OnItemCheckedChanged(SyncBrowserItemViewModel item)
    {
        if (!item.CanSelect && item.IsChecked)
            item.IsChecked = false;
        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        SelectedCount = _all.Count(i => i.IsChecked && i.CanSelect);
        SelectedCountText = _loc.Format("SyncBrowserSelectedFormat", SelectedCount);
        MergeSelectedText = _loc.Format("SyncBrowserMergeSelectedFormat", SelectedCount);
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CanMergeSelected));
        OnPropertyChanged(nameof(CanMergeAny));
    }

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
            SetStatus(_loc.Format("SyncBrowserOperationFailedFormat", ex.Message), isError: true);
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
}
