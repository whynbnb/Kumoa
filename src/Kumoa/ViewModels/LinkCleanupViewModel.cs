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

/// <summary>Deep link-cleanup panel: selectable styles/rules with a live preview before applying.</summary>
public sealed partial class LinkCleanupViewModel : ObservableObject
{
    private const int MaxPreviewItems = 200;
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private readonly string? _linkId;
    private readonly LinkCleanupScope _initialScope;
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
        ApplyRules(LinkCleanupPresets.Standard);
    }

    public string SubtitleText { get; }
    public bool IsSingleLink => _linkId is not null;
    public bool IsScopeSelectorVisible => _linkId is null;

    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

    public ObservableCollection<LinkCleanupChangeViewModel> Changes { get; } = [];
    public ObservableCollection<LinkCleanupScopeOption> ScopeOptions { get; } = [];

    [ObservableProperty]
    public partial LinkCleanupScopeOption? SelectedScopeOption { get; set; }

    private LinkCleanupScope CurrentScope => _linkId is null
        ? SelectedScopeOption?.Scope ?? _initialScope
        : LinkCleanupScopes.All;

    private string CurrentScopeName => SelectedScopeOption?.Name ?? _loc.Get("NavAll");

    [ObservableProperty]
    public partial bool RemoveTrackingParameters { get; set; }

    [ObservableProperty]
    public partial bool RemoveAggressiveTrackingParameters { get; set; }

    [ObservableProperty]
    public partial bool NormalizeGitHubRepositoryUrl { get; set; }

    [ObservableProperty]
    public partial bool NormalizeGitHubTitle { get; set; }

    [ObservableProperty]
    public partial bool RemoveFragment { get; set; }

    [ObservableProperty]
    public partial bool UpgradeToHttps { get; set; }

    [ObservableProperty]
    public partial bool StripWwwPrefix { get; set; }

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

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanApply));

    partial void OnSelectedScopeOptionChanged(LinkCleanupScopeOption? value)
    {
        if (_suppressScopeRefresh)
            return;
        _ = RefreshPreviewSafeAsync();
    }

    partial void OnRemoveTrackingParametersChanged(bool value) => OnRulesChanged();
    partial void OnRemoveAggressiveTrackingParametersChanged(bool value) => OnRulesChanged();
    partial void OnNormalizeGitHubRepositoryUrlChanged(bool value) => OnRulesChanged();
    partial void OnNormalizeGitHubTitleChanged(bool value) => OnRulesChanged();
    partial void OnRemoveFragmentChanged(bool value) => OnRulesChanged();
    partial void OnUpgradeToHttpsChanged(bool value) => OnRulesChanged();
    partial void OnStripWwwPrefixChanged(bool value) => OnRulesChanged();

    private void OnRulesChanged()
    {
        if (_suppressRuleRefresh)
            return;
        _ = RefreshPreviewSafeAsync();
    }

    private LinkCleanupRules BuildRules()
    {
        var rules = LinkCleanupRules.None;
        if (RemoveTrackingParameters)
            rules |= LinkCleanupRules.RemoveTrackingParameters;
        if (RemoveAggressiveTrackingParameters)
            rules |= LinkCleanupRules.RemoveAggressiveTrackingParameters;
        if (NormalizeGitHubRepositoryUrl)
            rules |= LinkCleanupRules.NormalizeGitHubRepositoryUrl;
        if (NormalizeGitHubTitle)
            rules |= LinkCleanupRules.NormalizeGitHubTitle;
        if (RemoveFragment)
            rules |= LinkCleanupRules.RemoveFragment;
        if (UpgradeToHttps)
            rules |= LinkCleanupRules.UpgradeToHttps;
        if (StripWwwPrefix)
            rules |= LinkCleanupRules.StripWwwPrefix;
        return rules;
    }

    private void ApplyRules(LinkCleanupRules rules)
    {
        _suppressRuleRefresh = true;
        RemoveTrackingParameters = rules.HasFlag(LinkCleanupRules.RemoveTrackingParameters);
        RemoveAggressiveTrackingParameters = rules.HasFlag(LinkCleanupRules.RemoveAggressiveTrackingParameters);
        NormalizeGitHubRepositoryUrl = rules.HasFlag(LinkCleanupRules.NormalizeGitHubRepositoryUrl);
        NormalizeGitHubTitle = rules.HasFlag(LinkCleanupRules.NormalizeGitHubTitle);
        RemoveFragment = rules.HasFlag(LinkCleanupRules.RemoveFragment);
        UpgradeToHttps = rules.HasFlag(LinkCleanupRules.UpgradeToHttps);
        StripWwwPrefix = rules.HasFlag(LinkCleanupRules.StripWwwPrefix);
        _suppressRuleRefresh = false;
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
