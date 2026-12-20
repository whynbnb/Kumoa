using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>Row in the tag manager list.</summary>
public sealed class TagManagerItemViewModel
{
    public TagManagerItemViewModel(TagSummary summary, LocalizationService loc)
    {
        Name = summary.Name;
        DisplayName = "#" + summary.Name;
        LinkCount = summary.LinkCount;
        CountText = summary.LinkCount > 0
            ? loc.Format("TagManagerLinkCountFormat", summary.LinkCount)
            : loc.Get("TagManagerUnused");
        IsUnused = summary.LinkCount == 0;
        var sources = summary.Sources.Select(source => source switch
        {
            TagSources.Manual => loc.Get("TagSourceManual"),
            TagSources.Imported => loc.Get("TagSourceImported"),
            TagSources.GitHub => loc.Get("TagSourceGitHub"),
            TagSources.Llm => loc.Get("TagSourceLlm"),
            _ => source,
        });
        SourcesText = summary.Sources.Count > 0
            ? loc.Format("TagManagerSourcesFormat", string.Join(" · ", sources))
            : string.Empty;
        HasSources = summary.Sources.Count > 0;
    }

    public string Name { get; }
    public string DisplayName { get; }
    public int LinkCount { get; }
    public string CountText { get; }
    public bool IsUnused { get; }
    public string SourcesText { get; }
    public bool HasSources { get; }
}

/// <summary>Rename, merge and delete tags while keeping their link associations and sources.</summary>
public sealed partial class TagManagerViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly LocalizationService _loc;

    public TagManagerViewModel(AppServices services)
    {
        _services = services;
        _loc = services.Localization;
    }

    public ObservableCollection<TagManagerItemViewModel> Tags { get; } = [];

    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }
    public event EventHandler? CloseRequested;

    [ObservableProperty]
    public partial TagManagerItemViewModel? SelectedTag { get; set; }

    [ObservableProperty]
    public partial string TargetName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasTags => Tags.Count > 0;
    public bool HasNoTags => Tags.Count == 0;
    public bool HasSelection => SelectedTag is not null;
    public bool HasNoSelection => SelectedTag is null;
    public string SelectedName => SelectedTag is null ? string.Empty : "#" + SelectedTag.Name;
    public string SelectedCountText => SelectedTag?.CountText ?? string.Empty;
    public string SelectedSourcesText => SelectedTag?.SourcesText ?? string.Empty;
    public bool HasSelectedSources => SelectedTag?.HasSources == true;

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnSelectedTagChanged(TagManagerItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        OnPropertyChanged(nameof(SelectedName));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectedSourcesText));
        OnPropertyChanged(nameof(HasSelectedSources));
        if (value is not null)
            TargetName = string.Empty;
    }

    public async Task InitializeAsync()
    {
        await LoadAsync();
    }

    private async Task LoadAsync(string? selectName = null)
    {
        var summaries = await _services.Repository.GetTagSummariesAsync();
        var keep = selectName ?? SelectedTag?.Name;
        Tags.Clear();
        foreach (var summary in summaries)
            Tags.Add(new TagManagerItemViewModel(summary, _loc));
        SelectedTag = Tags.FirstOrDefault(t => string.Equals(t.Name, keep, StringComparison.OrdinalIgnoreCase))
                      ?? Tags.FirstOrDefault();

        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(HasNoTags));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        OnPropertyChanged(nameof(SelectedName));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectedSourcesText));
        OnPropertyChanged(nameof(HasSelectedSources));
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }

    [RelayCommand]
    private void Done() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task RenameOrMergeAsync()
    {
        if (SelectedTag is null)
        {
            SetStatus(_loc.Get("TagManagerSelectRequired"), isError: true);
            return;
        }
        var target = TargetName.Trim();
        if (target.Length == 0)
        {
            SetStatus(_loc.Get("TagManagerNameRequired"), isError: true);
            return;
        }

        var sourceName = SelectedTag.Name;
        try
        {
            var result = await _services.Repository.RenameTagAsync(sourceName, target);
            await LoadAsync(result.TargetName);
            SetStatus(_loc.Format(
                result.Merged ? "TagManagerMergedFormat" : "TagManagerRenamedFormat",
                result.SourceName,
                result.TargetName));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task ConvertToVirtualFolderAsync()
    {
        if (SelectedTag is null)
        {
            SetStatus(_loc.Get("TagManagerSelectRequired"), isError: true);
            return;
        }
        var name = SelectedTag.Name;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(
                _loc.Get("TagManagerConvertConfirmTitle"),
                _loc.Format("TagManagerConvertConfirmMessageFormat", name)))
        {
            return;
        }

        try
        {
            var result = await _services.Repository.ConvertTagToVirtualFolderAsync(name);
            await LoadAsync();
            SetStatus(_loc.Format("TagManagerConvertedFormat", name, result.LinksLinked));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedTag is null)
        {
            SetStatus(_loc.Get("TagManagerSelectRequired"), isError: true);
            return;
        }
        var name = SelectedTag.Name;
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(_loc.Get("TagManagerDeleteConfirmTitle"), _loc.Format("TagManagerDeleteConfirmMessageFormat", name)))
        {
            return;
        }

        try
        {
            await _services.Repository.DeleteTagAsync(name);
            await LoadAsync();
            SetStatus(_loc.Format("TagManagerDeletedFormat", name));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task DeleteOrphansAsync()
    {
        try
        {
            var count = await _services.Repository.DeleteOrphanTagsAsync();
            await LoadAsync();
            SetStatus(_loc.Format("TagManagerOrphansDeletedFormat", count));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }
}
