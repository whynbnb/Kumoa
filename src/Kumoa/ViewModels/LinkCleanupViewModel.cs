using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>One preview row in the deep link-cleanup panel.</summary>
public sealed record LinkCleanupChangeViewModel(
    string Title,
    string NewTitle,
    string OldUrl,
    string NewUrl,
    bool Conflict,
    bool CanApply,
    string StatusText)
{
    public bool HasTitleChange => !string.Equals(Title, NewTitle, StringComparison.Ordinal);
}

/// <summary>A category option for filtering the rule list in the deep cleanup panel.</summary>
public sealed record LinkCleanupRuleCategoryOption(string Key, string DisplayName);

/// <summary>One toggleable cleanup rule in the deep cleanup panel.</summary>
public sealed partial class LinkCleanupRuleViewModel : ObservableObject
{
    private readonly Action _onChanged;

    public LinkCleanupRuleViewModel(
        string categoryKey,
        LinkCleanupRules flag,
        string name,
        string description,
        Action onChanged)
    {
        CategoryKey = categoryKey;
        Flag = flag;
        Name = name;
        Description = description;
        _onChanged = onChanged;
    }

    public string CategoryKey { get; }
    public LinkCleanupRules Flag { get; }
    public string Name { get; }
    public string Description { get; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;

    partial void OnIsEnabledChanged(bool value) => _onChanged();
}

/// <summary>Deep link-cleanup panel: selectable styles/rules with a live preview before applying.</summary>
public sealed partial class LinkCleanupViewModel : ObservableObject
{
    private const int MaxPreviewItems = 200;
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private readonly string? _linkId;
    private readonly LinkCleanupScope _initialScope;
    private readonly List<LinkCleanupRuleViewModel> _rules;
    private bool _suppressRuleRefresh;
    private bool _suppressScopeRefresh;
    private int _previewVersion;

    public LinkCleanupViewModel(AppServices services, string? linkId = null, LinkCleanupScope? initialScope = null)
    {
        _services = services;
        _loc = services.Localization;
        _linkId = string.IsNullOrWhiteSpace(linkId) ? null : linkId;
        _initialScope = initialScope ?? LinkCleanupScopes.All;
        SubtitleText = _linkId is null
            ? _loc.Get("LinkCleanupWindowSubtitle")
            : _loc.Get("LinkCleanupWindowSubtitleSingle");

        _rules =
        [
            new("tracking", LinkCleanupRules.RemoveTrackingParameters,
                _loc.Get("LinkCleanupRuleTracking"), _loc.Get("LinkCleanupRuleTrackingDesc"), OnRulesChanged),
            new("tracking", LinkCleanupRules.RemoveAggressiveTrackingParameters,
                _loc.Get("LinkCleanupRuleAggressive"), _loc.Get("LinkCleanupRuleAggressiveDesc"), OnRulesChanged),
            new("github", LinkCleanupRules.NormalizeGitHubRepositoryUrl,
                _loc.Get("LinkCleanupRuleGitHub"), _loc.Get("LinkCleanupRuleGitHubDesc"), OnRulesChanged),
            new("github", LinkCleanupRules.NormalizeGitHubTitle,
                _loc.Get("LinkCleanupRuleGitHubTitle"), _loc.Get("LinkCleanupRuleGitHubTitleDesc"), OnRulesChanged),
            new("url", LinkCleanupRules.RemoveFragment,
                _loc.Get("LinkCleanupRuleFragment"), _loc.Get("LinkCleanupRuleFragmentDesc"), OnRulesChanged),
            new("url", LinkCleanupRules.UpgradeToHttps,
                _loc.Get("LinkCleanupRuleHttps"), _loc.Get("LinkCleanupRuleHttpsDesc"), OnRulesChanged),
            new("url", LinkCleanupRules.StripWwwPrefix,
                _loc.Get("LinkCleanupRuleWww"), _loc.Get("LinkCleanupRuleWwwDesc"), OnRulesChanged),
        ];
        TrackingRules = _rules.Where(r => r.CategoryKey == "tracking").ToList();
        GitHubRules = _rules.Where(r => r.CategoryKey == "github").ToList();
        UrlRules = _rules.Where(r => r.CategoryKey == "url").ToList();
        RuleCategories =
        [
            new("all", _loc.Get("LinkCleanupRuleCategoryAll")),
            new("tracking", _loc.Get("LinkCleanupRuleCategoryTracking")),
            new("github", _loc.Get("LinkCleanupRuleCategoryGitHub")),
            new("url", _loc.Get("LinkCleanupRuleCategoryUrl")),
        ];
        SelectedRuleCategory = RuleCategories[0];
        RefreshVisibleRules();
        ApplyRules(LinkCleanupPresets.Standard);
    }

    public string SubtitleText { get; }
    public bool IsSingleLink => _linkId is not null;
    public bool IsScopeSelectorVisible => _linkId is null;

    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

    public ObservableCollection<LinkCleanupChangeViewModel> Changes { get; } = [];
    public ObservableCollection<LinkCleanupScopeOption> ScopeOptions { get; } = [];
    public IReadOnlyList<LinkCleanupRuleViewModel> TrackingRules { get; }
    public IReadOnlyList<LinkCleanupRuleViewModel> GitHubRules { get; }
    public IReadOnlyList<LinkCleanupRuleViewModel> UrlRules { get; }
    public IReadOnlyList<LinkCleanupRuleCategoryOption> RuleCategories { get; }

    [ObservableProperty]
    public partial LinkCleanupScopeOption? SelectedScopeOption { get; set; }

    [ObservableProperty]
    public partial LinkCleanupRuleCategoryOption? SelectedRuleCategory { get; set; }

    [ObservableProperty]
    public partial string RuleFilterText { get; set; } = string.Empty;

    private LinkCleanupScope CurrentScope => _linkId is null
        ? SelectedScopeOption?.Scope ?? _initialScope
        : LinkCleanupScopes.All;

    private string CurrentScopeName => SelectedScopeOption?.Name ?? _loc.Get("NavAll");

    [ObservableProperty]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    public partial int UpdateCount { get; set; }

    [ObservableProperty]
    public partial int ConflictCount { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string BusyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    public bool AppliedAny { get; private set; }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasChanges => TotalCount > 0;
    public bool HasNoChanges => TotalCount == 0;
    public bool HasConflicts => ConflictCount > 0;
    public bool IsPreviewCapped => TotalCount > MaxPreviewItems;
    public string PreviewCappedText => IsPreviewCapped
        ? _loc.Format("LinkCleanupPreviewCappedFormat", MaxPreviewItems, TotalCount)
        : string.Empty;
    public string PreviewSummaryText => _loc.Format("LinkCleanupPreviewSummaryFormat", TotalCount, UpdateCount, ConflictCount);
    public string ApplyButtonText => UpdateCount > 0
        ? _loc.Format("LinkCleanupApplyButtonFormat", UpdateCount)
        : _loc.Get("LinkCleanupApplyButton");
    public bool CanApply => !IsBusy && UpdateCount > 0;

    public bool HasTrackingRules => TrackingRules.Any(r => r.IsVisible);
    public bool HasGitHubRules => GitHubRules.Any(r => r.IsVisible);
    public bool HasUrlRules => UrlRules.Any(r => r.IsVisible);
    public bool HasNoVisibleRules => _rules.All(r => !r.IsVisible);
    public bool IsRuleFilterActive => SelectedRuleCategory is { Key: not "all" } || !string.IsNullOrWhiteSpace(RuleFilterText);
    public int VisibleRuleCount => _rules.Count(r => r.IsVisible);
    public int EnabledRuleCount => _rules.Count(r => r.IsEnabled);
    public string RuleFilterSummaryText => _loc.Format(
        "LinkCleanupRuleFilterSummaryFormat", VisibleRuleCount, _rules.Count, EnabledRuleCount);

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanApply));

    partial void OnSelectedScopeOptionChanged(LinkCleanupScopeOption? value)
    {
        if (_suppressScopeRefresh)
            return;
        _ = RefreshPreviewSafeAsync();
    }

    partial void OnSelectedRuleCategoryChanged(LinkCleanupRuleCategoryOption? value) => RefreshVisibleRules();
    partial void OnRuleFilterTextChanged(string value) => RefreshVisibleRules();

    private void OnRulesChanged()
    {
        if (_suppressRuleRefresh)
            return;
        OnPropertyChanged(nameof(RuleFilterSummaryText));
        _ = RefreshPreviewSafeAsync();
    }

    private void RefreshVisibleRules()
    {
        var category = SelectedRuleCategory?.Key ?? "all";
        var query = RuleFilterText.Trim();
        foreach (var rule in _rules)
        {
            var matchesCategory = category == "all" || string.Equals(rule.CategoryKey, category, StringComparison.Ordinal);
            var matchesQuery = query.Length == 0 ||
                rule.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                rule.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
            rule.IsVisible = matchesCategory && matchesQuery;
        }
        OnPropertyChanged(nameof(HasTrackingRules));
        OnPropertyChanged(nameof(HasGitHubRules));
        OnPropertyChanged(nameof(HasUrlRules));
        OnPropertyChanged(nameof(HasNoVisibleRules));
        OnPropertyChanged(nameof(IsRuleFilterActive));
        OnPropertyChanged(nameof(RuleFilterSummaryText));
    }

    [RelayCommand]
    private void ClearRuleFilter()
    {
        SelectedRuleCategory = RuleCategories[0];
        RuleFilterText = string.Empty;
        RefreshVisibleRules();
    }

    private LinkCleanupRules BuildRules()
    {
        var rules = LinkCleanupRules.None;
        foreach (var rule in _rules)
        {
            if (rule.IsEnabled)
                rules |= rule.Flag;
        }
        return rules;
    }

    private void ApplyRules(LinkCleanupRules rules)
    {
        _suppressRuleRefresh = true;
        try
        {
            foreach (var rule in _rules)
                rule.IsEnabled = rules.HasFlag(rule.Flag);
        }
        finally
        {
            _suppressRuleRefresh = false;
        }
        OnPropertyChanged(nameof(RuleFilterSummaryText));
    }

    public async Task InitializeAsync()
    {
        if (_linkId is null)
        {
            var links = await _services.Repository.GetLinksAsync();
            var folders = await _services.Repository.GetFoldersAsync();
            var options = LinkCleanupScopeCatalog.Build(_loc, links, folders);
            _suppressScopeRefresh = true;
            try
            {
                ScopeOptions.Clear();
                foreach (var option in options)
                    ScopeOptions.Add(option);
                SelectedScopeOption = ScopeOptions.FirstOrDefault(o => o.Scope == _initialScope)
                                      ?? ScopeOptions[0];
            }
            finally
            {
                _suppressScopeRefresh = false;
            }
        }
        await RefreshPreviewAsync();
    }

    [RelayCommand]
    private void ApplyPreset(string key)
    {
        ApplyRules(key switch
        {
            "light" => LinkCleanupPresets.Light,
            "aggressive" => LinkCleanupPresets.Aggressive,
            _ => LinkCleanupPresets.Standard,
        });
        _ = RefreshPreviewSafeAsync();
    }

    [RelayCommand]
    private async Task ReloadPreviewAsync()
    {
        await RefreshPreviewSafeAsync();
    }

    private async Task RefreshPreviewSafeAsync()
    {
        if (IsBusy)
            return;
        try
        {
            await RefreshPreviewAsync();
        }
        catch (Exception ex)
        {
            SetStatus(_loc.Format("ManagerOperationFailedFormat", ex.Message), isError: true);
        }
    }

    private async Task RefreshPreviewAsync()
    {
        var version = Interlocked.Increment(ref _previewVersion);
        var rules = BuildRules();
        var preview = _linkId is null
            ? await _services.Repository.PreviewLinkCleanupAsync(rules, CurrentScope)
            : await _services.Repository.PreviewLinkCleanupForLinkAsync(_linkId, rules);
        if (version != _previewVersion)
            return;

        Changes.Clear();
        var updateText = _loc.Get("LinkCleanupUpdateBadge");
        var conflictText = _loc.Get("LinkCleanupConflictBadge");
        foreach (var change in preview.Changes.Take(MaxPreviewItems))
        {
            Changes.Add(new LinkCleanupChangeViewModel(
                change.Title,
                change.NewTitle,
                change.OldUrl,
                change.NewUrl,
                change.Conflict,
                !change.Conflict,
                change.Conflict ? conflictText : updateText));
        }

        TotalCount = preview.TotalCount;
        UpdateCount = preview.UpdateCount;
        ConflictCount = preview.ConflictCount;
        NotifyPreviewChanged();
    }

    private void NotifyPreviewChanged()
    {
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasNoChanges));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(IsPreviewCapped));
        OnPropertyChanged(nameof(PreviewCappedText));
        OnPropertyChanged(nameof(PreviewSummaryText));
        OnPropertyChanged(nameof(ApplyButtonText));
        OnPropertyChanged(nameof(CanApply));
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (IsBusy || UpdateCount == 0)
            return;

        var isSingleLink = _linkId is not null;
        var scope = CurrentScope;
        var scopeName = CurrentScopeName;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(
                _loc.Get("LinkCleanupApplyConfirmTitle"),
                isSingleLink
                    ? _loc.Format("LinkCleanupApplyConfirmMessageFormatSingle", UpdateCount, ConflictCount)
                    : _loc.Format("LinkCleanupApplyConfirmMessageFormat", scopeName, UpdateCount, ConflictCount)))
        {
            return;
        }

        IsBusy = true;
        BusyText = _loc.Get("LinkCleanupApplying");
        try
        {
            var rules = BuildRules();
            // Bulk cleanup can touch thousands of links, so keep a safety snapshot. Single-link
            // cleanup is small and reversible through its undo toast.
            if (!isSingleLink)
                await _services.Backup.CreateSafetySnapshotAsync(_loc.Get("SnapshotLabelBeforeCleanup"), "auto-cleanup");
            var result = _linkId is null
                ? await _services.Repository.ApplyLinkCleanupAsync(rules, scope)
                : await _services.Repository.ApplyLinkCleanupForLinkAsync(_linkId, rules);
            if (result.Updated > 0)
                AppliedAny = true;
            await RefreshPreviewAsync();
            SetStatus(_loc.Format("LinkCleanupAppliedFormat", result.Updated, result.SkippedConflicts));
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
}
