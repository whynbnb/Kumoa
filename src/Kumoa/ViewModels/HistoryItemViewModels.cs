using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>One historical LLM analysis row in the link detail panel.</summary>
public sealed partial class AnalysisHistoryItemViewModel : ObservableObject
{
    private readonly Func<long, Task> _onApply;

    public AnalysisHistoryItemViewModel(
        AnalysisHistoryRecord record,
        LocalizationService loc,
        Func<long, Task> onApply)
    {
        Id = record.Id;
        Succeeded = record.Succeeded;
        CanApply = record.Succeeded;
        TimeText = record.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        ModelText = record.Succeeded
            ? string.Join(" · ", new[] { record.ProviderName, record.Model }.Where(p => !string.IsNullOrWhiteSpace(p)))
            : loc.Get("HistoryFailedLabel");
        if (string.IsNullOrWhiteSpace(ModelText))
            ModelText = loc.Get("HistoryUnknownModel");
        SummaryText = record.Succeeded
            ? record.Summary
            : (string.IsNullOrWhiteSpace(record.Error) ? loc.Get("AnalysisFailedLabel") : record.Error);
        CategoryText = record.Category;
        HasCategory = record.Succeeded && !string.IsNullOrWhiteSpace(record.Category);
        TagsText = string.Join("  ·  ", record.Tags);
        HasTags = record.Succeeded && record.Tags.Count > 0;
        _onApply = onApply;
    }

    public long Id { get; }
    public bool Succeeded { get; }
    public bool CanApply { get; }
    public string TimeText { get; }
    public string ModelText { get; }
    public string SummaryText { get; }
    public string CategoryText { get; }
    public bool HasCategory { get; }
    public string TagsText { get; }
    public bool HasTags { get; }

    [RelayCommand]
    private Task ApplyAsync() => _onApply(Id);
}

/// <summary>One historical page metadata snapshot row in the link detail panel.</summary>
public sealed partial class PageSnapshotItemViewModel : ObservableObject
{
    private readonly PageSnapshotRecord _record;
    private readonly Action<PageSnapshotRecord>? _onRead;

    public PageSnapshotItemViewModel(PageSnapshotRecord record, LocalizationService loc, Action<PageSnapshotRecord>? onRead = null)
    {
        _record = record;
        _onRead = onRead;
        TimeText = record.FetchedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        TitleText = string.IsNullOrWhiteSpace(record.Title) ? loc.Get("HistoryUntitledPage") : record.Title;
        DescriptionText = record.Description;
        ExcerptText = record.Excerpt;
        SiteNameText = record.SiteName;
        HasDescription = !string.IsNullOrWhiteSpace(record.Description);
        HasExcerpt = !string.IsNullOrWhiteSpace(record.Excerpt);
        HasSiteName = !string.IsNullOrWhiteSpace(record.SiteName);
        HasContent = !string.IsNullOrWhiteSpace(record.Content);
        ReadText = loc.Get("HistoryReadContent");
        var method = PageFetchMethods.Normalize(record.FetchMethod);
        IsCdpSnapshot = string.Equals(method, PageFetchMethods.Cdp, StringComparison.Ordinal);
        FetchMethodText = DescribeFetchMethod(method, loc);
    }

    public static string DescribeFetchMethod(string? method, LocalizationService loc)
    {
        var normalized = PageFetchMethods.Normalize(method);
        return normalized switch
        {
            PageFetchMethods.Http => loc.Get("SnapshotMethodHttp"),
            PageFetchMethods.Cdp => loc.Get("SnapshotMethodCdp"),
            _ => normalized,
        };
    }

    public string FetchMethodText { get; }
    public bool IsCdpSnapshot { get; }
    public string TimeText { get; }
    public string TitleText { get; }
    public string DescriptionText { get; }
    public string ExcerptText { get; }
    public string SiteNameText { get; }
    public bool HasDescription { get; }
    public bool HasExcerpt { get; }
    public bool HasSiteName { get; }
    public bool HasContent { get; }
    public string ReadText { get; }

    [RelayCommand]
    private void Read() => _onRead?.Invoke(_record);
}
