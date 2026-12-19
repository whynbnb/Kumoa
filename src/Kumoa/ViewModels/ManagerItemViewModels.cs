using System.Globalization;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Services;

namespace Kumoa.ViewModels;

public sealed record CleanupModeOption(string Key, string DisplayName);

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
