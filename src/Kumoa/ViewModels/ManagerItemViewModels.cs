using System.Globalization;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Services;

namespace Kumoa.ViewModels;

public sealed record CleanupModeOption(string Key, string DisplayName);

/// <summary>Row for a quick-cleanup rule anomaly (conflicting or invalid URL).</summary>
public sealed partial class LinkCleanupAnomalyItemViewModel : ObservableObject
{
    private readonly Func<LinkCleanupAnomalyItemViewModel, Task> _onResolve;

    public LinkCleanupAnomalyItemViewModel(
        string linkId,
        string title,
        string oldUrl,
        string newUrl,
        string newTitle,
        LinkCleanupIssueKind kind,
        string badgeText,
        string tooltip,
        string resolveText,
        string resolveTooltip,
        Func<LinkCleanupAnomalyItemViewModel, Task> onResolve)
    {
        LinkId = linkId;
        Title = title;
        OldUrl = oldUrl;
        NewUrl = newUrl;
        NewTitle = newTitle;
        Kind = kind;
        BadgeText = badgeText;
        Tooltip = tooltip;
        ResolveText = resolveText;
        ResolveTooltip = resolveTooltip;
        _onResolve = onResolve;
    }

    public string LinkId { get; }
    public string Title { get; }
    public string OldUrl { get; }
    public string NewUrl { get; }
    public string NewTitle { get; }
    public LinkCleanupIssueKind Kind { get; }
    public string BadgeText { get; }
    public string Tooltip { get; }
    public string ResolveText { get; }
    public string ResolveTooltip { get; }
    public bool HasNewUrl => !string.IsNullOrWhiteSpace(NewUrl);
    public bool CanResolve => Kind == LinkCleanupIssueKind.Conflict && HasNewUrl;

    [RelayCommand]
    private Task ResolveAsync() => _onResolve(this);
}

/// <summary>Row for a top category/domain/tag in the overview tab.</summary>
public sealed record CountedNameItemViewModel(string Name, string CountText);

/// <summary>Row for one local time-slice snapshot in the data manager.</summary>
public sealed partial class SnapshotItemViewModel : ObservableObject
{
    private readonly Func<string, Task> _onRestore;
    private readonly Func<string, Task> _onExport;
    private readonly Func<string, Task> _onDelete;

    public SnapshotItemViewModel(
        SnapshotInfo info,
        LocalizationService loc,
        Func<string, Task> onRestore,
        Func<string, Task> onExport,
        Func<string, Task> onDelete)
    {
        Id = info.Id;
        Label = string.IsNullOrWhiteSpace(info.Label) ? KindTextFor(info.Kind, loc) : info.Label;
        Kind = info.Kind;
        KindText = KindTextFor(info.Kind, loc);
        IsManual = info.Kind == "manual";
        CreatedAtText = info.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        CountsText = loc.Format("SnapshotCountsFormat", info.LinkCount, info.FolderCount);
        SizeText = FormatSize(info.SizeBytes);
        Tooltip = info.FilePath;
        _onRestore = onRestore;
        _onExport = onExport;
        _onDelete = onDelete;
    }

    public string Id { get; }
    public string Label { get; }
    public string Kind { get; }
    public string KindText { get; }
    public bool IsManual { get; }
    public bool IsAuto => !IsManual;
    public string CreatedAtText { get; }
    public string CountsText { get; }
    public string SizeText { get; }
    public string Tooltip { get; }

    [RelayCommand]
    private Task RestoreAsync() => _onRestore(Id);

    [RelayCommand]
    private Task ExportAsync() => _onExport(Id);

    [RelayCommand]
    private Task DeleteAsync() => _onDelete(Id);

    private static string KindTextFor(string kind, LocalizationService loc) => kind switch
    {
        "manual" => loc.Get("SnapshotKindManual"),
        "auto-daily" => loc.Get("SnapshotKindAutoDaily"),
        "auto-import" => loc.Get("SnapshotKindAutoImport"),
        "auto-delete" => loc.Get("SnapshotKindAutoDelete"),
        "auto-restore" => loc.Get("SnapshotKindAutoRestore"),
        "auto-cleanup" => loc.Get("SnapshotKindAutoCleanup"),
        "auto-sync" => loc.Get("SnapshotKindAutoSync"),
        _ => loc.Get("SnapshotKindAuto"),
    };

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024)
            return (bytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= 1024)
            return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}

/// <summary>One category/folder/tag/domain group that can be deleted from the cleanup tab.</summary>
public sealed partial class CleanupGroupViewModel : ObservableObject
{
    private readonly Func<CleanupGroupViewModel, Task> _onDelete;

    public CleanupGroupViewModel(
        string kind,
        string key,
        string displayName,
        string tooltip,
        int count,
        int depth,
        string deleteText,
        Func<CleanupGroupViewModel, Task> onDelete)
    {
        Kind = kind;
        Key = key;
        DisplayName = displayName;
        Tooltip = tooltip;
        CountText = count.ToString(CultureInfo.InvariantCulture);
        IndentMargin = new Thickness(depth * 12, 0, 0, 0);
        DeleteText = deleteText;
        _onDelete = onDelete;
    }

    public string Kind { get; }
    public string Key { get; }
    public string DisplayName { get; }
    public string Tooltip { get; }
    public string CountText { get; }
    public Thickness IndentMargin { get; }
    public string DeleteText { get; }

    [RelayCommand]
    private Task DeleteAsync() => _onDelete(this);
}

/// <summary>Row for a soft-deleted link in the trash tab.</summary>
public sealed partial class TrashLinkItemViewModel : ObservableObject
{
    private readonly Func<string, Task> _onRestore;
    private readonly Func<string, Task> _onPurge;

    public TrashLinkItemViewModel(
        LinkRecord link,
        LocalizationService loc,
        Func<string, Task> onRestore,
        Func<string, Task> onPurge)
    {
        Id = link.Id;
        Title = link.DisplayTitle;
        Url = Kumoa.Core.Utilities.UrlNormalizer.GetDisplayUrl(link.Url, 104);
        FolderText = string.IsNullOrWhiteSpace(link.FolderPath) ? loc.Get("DetailNoFolder") : link.FolderPath;
        var time = link.DeletedAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty;
        DeletedAtText = loc.Format("TrashDeletedAtFormat", time);
        TagsText = string.Join("  ·  ", link.Tags);
        HasTags = link.Tags.Count > 0;
        _onRestore = onRestore;
        _onPurge = onPurge;
    }

    public string Id { get; }
    public string Title { get; }
    public string Url { get; }
    public string FolderText { get; }
    public string DeletedAtText { get; }
    public string TagsText { get; }
    public bool HasTags { get; }

    [RelayCommand]
    private Task RestoreAsync() => _onRestore(Id);

    [RelayCommand]
    private Task PurgeAsync() => _onPurge(Id);
}

/// <summary>Row for a soft-deleted folder root in the trash tab.</summary>
public sealed partial class TrashFolderItemViewModel : ObservableObject
{
    private readonly Func<string, Task> _onRestore;
    private readonly Func<string, Task> _onPurge;

    public TrashFolderItemViewModel(
        FolderRecord folder,
        LocalizationService loc,
        Func<string, Task> onRestore,
        Func<string, Task> onPurge)
    {
        Id = folder.Id;
        Path = folder.Path;
        var time = folder.DeletedAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty;
        DeletedAtText = loc.Format("TrashDeletedAtFormat", time);
        _onRestore = onRestore;
        _onPurge = onPurge;
    }

    public string Id { get; }
    public string Path { get; }
    public string DeletedAtText { get; }

    [RelayCommand]
    private Task RestoreAsync() => _onRestore(Id);

    [RelayCommand]
    private Task PurgeAsync() => _onPurge(Id);
}

/// <summary>One line in an import diff (a bookmark or folder change).</summary>
public sealed record ImportChangeLine(string KindText, string DetailText);

/// <summary>Row for one tracked import run, including its diff against the previous import.</summary>
public sealed partial class ImportRunItemViewModel : ObservableObject
{
    private readonly Func<string, Task> _onUndo;

    public ImportRunItemViewModel(ImportRunRecord run, LocalizationService loc, Func<string, Task> onUndo)
    {
        Id = run.Id;
        IsUndone = run.IsUndone;
        CanUndo = !run.IsUndone && (run.Added > 0 || run.FoldersAdded > 0);
        UndoText = loc.Get("ImportRunUndoAction");
        UndoneText = loc.Get("ImportRunUndoneBadge");
        _onUndo = onUndo;
        SourceName = string.IsNullOrWhiteSpace(run.SourceName) ? run.SourceFile : run.SourceName;
        SourceKindText = loc.Get(run.IsRecognizedSource ? "ImportRunRecognizedBadge" : "ImportRunNewBadge");
        IsRecognizedSource = run.IsRecognizedSource;
        TimeText = string.Join(" · ", new[]
        {
            run.ImportedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            run.Browser,
            run.SourceFile,
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        SummaryText = loc.Format("ImportRunSummaryFormat", run.Total, run.Added, run.Skipped, run.FoldersAdded);

        var lines = new List<ImportChangeLine>();
        void Add(string kindKey, IEnumerable<string> parts)
        {
            var detail = string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
            lines.Add(new ImportChangeLine(loc.Get(kindKey), detail));
        }

        string FolderOrUnfiled(string path) => string.IsNullOrWhiteSpace(path) ? loc.Get("DetailNoFolder") : path;

        foreach (var item in run.Diff.Added)
            Add("ImportChangeKindAdded", [item.Title, FolderOrUnfiled(item.NewFolderPath)]);
        foreach (var item in run.Diff.Removed)
            Add("ImportChangeKindRemoved", [item.Title, FolderOrUnfiled(item.OldFolderPath)]);
        foreach (var item in run.Diff.Moved)
            Add("ImportChangeKindMoved", [item.Title, $"{FolderOrUnfiled(item.OldFolderPath)} → {FolderOrUnfiled(item.NewFolderPath)}"]);
        foreach (var item in run.Diff.Renamed)
            Add("ImportChangeKindRenamed", [$"{item.OldTitle} → {item.Title}", item.NewFolderPath]);
        foreach (var path in run.Diff.FoldersAdded)
            Add("ImportChangeKindFolderAdded", [path]);
        foreach (var path in run.Diff.FoldersRemoved)
            Add("ImportChangeKindFolderRemoved", [path]);
        foreach (var folder in run.Diff.FoldersRenamed)
            Add("ImportChangeKindFolderRenamed", [$"{folder.OldPath} → {folder.NewPath}"]);
        foreach (var folder in run.Diff.FoldersMoved)
            Add("ImportChangeKindFolderMoved", [$"{folder.OldPath} → {folder.NewPath}"]);

        ChangeLines = lines;
    }

    public string Id { get; }
    public bool IsUndone { get; }
    public bool CanUndo { get; }
    public string UndoText { get; }
    public string UndoneText { get; }
    public string SourceName { get; }
    public string SourceKindText { get; }
    public bool IsRecognizedSource { get; }
    public string TimeText { get; }
    public string SummaryText { get; }
    public IReadOnlyList<ImportChangeLine> ChangeLines { get; }
    public bool HasChanges => ChangeLines.Count > 0;
    public bool HasNoChanges => ChangeLines.Count == 0;

    [RelayCommand]
    private Task UndoAsync() => _onUndo(Id);
}
