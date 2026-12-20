using Avalonia;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Kumoa.ViewModels;

/// <summary>Sidebar folder or tag row with its own toggle command.</summary>
public sealed partial class FilterOptionViewModel : ObservableObject
{
    private readonly Action<string> _onSelect;

    public FilterOptionViewModel(string key, string displayName, int count, bool isSelected, string? tooltip, Action<string> onSelect)
    {
        Key = key;
        DisplayName = displayName;
        Count = count;
        IsSelected = isSelected;
        Tooltip = string.IsNullOrWhiteSpace(tooltip) ? displayName : tooltip;
        _onSelect = onSelect;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string Tooltip { get; }
    public string CountText => Count.ToString();

    [ObservableProperty]
    public partial int Count { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(CountText));

    [RelayCommand]
    private void Select() => _onSelect(Key);
}

public sealed record SortOptionViewModel(string Key, string DisplayName);

/// <summary>Choice row for the category/domain/status filter drop-downs.</summary>
public sealed partial class FilterChoiceViewModel : ObservableObject
{
    public FilterChoiceViewModel(string key, string displayName)
    {
        Key = key;
        DisplayName = displayName;
    }

    public string Key { get; }

    [ObservableProperty]
    public partial string DisplayName { get; set; }
}

/// <summary>Folder row inside the advanced filter flyout with independent "only" and "exclude" toggles.</summary>
public sealed partial class AdvancedFolderOptionViewModel : ObservableObject
{
    private readonly Action<string> _onInclude;
    private readonly Action<string> _onExclude;

    public AdvancedFolderOptionViewModel(
        string key,
        string displayName,
        string path,
        int depth,
        int count,
        bool isIncluded,
        bool isExcluded,
        Action<string> onInclude,
        Action<string> onExclude)
    {
        Key = key;
        DisplayName = displayName;
        Tooltip = string.IsNullOrWhiteSpace(path) ? displayName : path;
        Depth = depth;
        Count = count;
        IsIncluded = isIncluded;
        IsExcluded = isExcluded;
        _onInclude = onInclude;
        _onExclude = onExclude;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string Tooltip { get; }
    public int Depth { get; }
    public string CountText => Count.ToString();
    public Thickness IndentMargin => new(Depth * 10, 0, 0, 0);

    [ObservableProperty]
    public partial int Count { get; set; }

    [ObservableProperty]
    public partial bool IsIncluded { get; set; }

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(CountText));

    [ObservableProperty]
    public partial bool IsExcluded { get; set; }

    [RelayCommand]
    private void Include() => _onInclude(Key);

    [RelayCommand]
    private void Exclude() => _onExclude(Key);
}
