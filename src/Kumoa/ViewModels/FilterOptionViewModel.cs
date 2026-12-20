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
    public int Count { get; }
    public string Tooltip { get; }
    public string CountText => Count.ToString();

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => _onSelect(Key);
}

public sealed record SortOptionViewModel(string Key, string DisplayName);

/// <summary>Choice row for the category/domain/status filter drop-downs.</summary>
public sealed record FilterChoiceViewModel(string Key, string DisplayName);

/// <summary>Selectable folder row inside the advanced filter flyout.</summary>
public sealed partial class AdvancedFolderOptionViewModel : ObservableObject
{
    private readonly Action<string> _onToggle;

    public AdvancedFolderOptionViewModel(
        string key,
        string displayName,
        string path,
        int depth,
        int count,
        bool isSelected,
        Action<string> onToggle)
    {
        Key = key;
        DisplayName = displayName;
        Tooltip = string.IsNullOrWhiteSpace(path) ? displayName : path;
        Depth = depth;
        Count = count;
        IsSelected = isSelected;
        _onToggle = onToggle;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string Tooltip { get; }
    public int Depth { get; }
    public int Count { get; }
    public string CountText => Count.ToString();
    public Thickness IndentMargin => new(Depth * 10, 0, 0, 0);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Toggle() => _onToggle(Key);
}
