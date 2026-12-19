using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Kumoa.ViewModels;

/// <summary>Sidebar row for a folder in the unlimited-depth folder tree.</summary>
public sealed partial class FolderOptionViewModel : ObservableObject
{
    private readonly Action<string> _onSelect;
    private readonly Action<string> _onToggleExpand;

    public FolderOptionViewModel(
        string key,
        string displayName,
        string fullPath,
        int depth,
        int count,
        bool isSelected,
        bool hasChildren,
        bool isExpanded,
        Action<string> onSelect,
        Action<string> onToggleExpand)
    {
        Key = key;
        DisplayName = displayName;
        Tooltip = string.IsNullOrWhiteSpace(fullPath) ? displayName : fullPath;
        Depth = depth;
        Count = count;
        HasChildren = hasChildren;
        IsSelected = isSelected;
        IsExpanded = isExpanded;
        _onSelect = onSelect;
        _onToggleExpand = onToggleExpand;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string Tooltip { get; }
    public int Depth { get; }
    public int Count { get; }
    public string CountText => Count.ToString();
    public bool HasChildren { get; }
    public bool HasNoChildren => !HasChildren;
    public Thickness IndentMargin => new(Depth * 12, 0, 0, 0);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public bool IsCollapsed => !IsExpanded;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(IsCollapsed));

    [RelayCommand]
    private void Select() => _onSelect(Key);

    [RelayCommand]
    private void ToggleExpand() => _onToggleExpand(Key);
}
