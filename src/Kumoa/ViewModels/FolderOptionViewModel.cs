using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Kumoa.ViewModels;

/// <summary>Callbacks supplied by MainViewModel for a folder row's selection and context menu.</summary>
public sealed record FolderOptionActions(
    Action<string> Select,
    Action<string> ToggleExpand,
    Func<string, Task> CreateSubfolder,
    Func<string, Task> Rename,
    Func<string, Task> Move,
    Func<string, Task> Delete,
    Func<string, Task> ConvertToVirtual);

/// <summary>Sidebar row for a folder in the unlimited-depth folder tree.</summary>
public sealed partial class FolderOptionViewModel : ObservableObject
{
    private readonly FolderOptionActions _actions;

    public FolderOptionViewModel(
        string key,
        string displayName,
        string fullPath,
        int depth,
        int count,
        bool isSelected,
        bool hasChildren,
        bool isExpanded,
        FolderOptionActions actions)
    {
        Key = key;
        DisplayName = displayName;
        Tooltip = string.IsNullOrWhiteSpace(fullPath) ? displayName : fullPath;
        Depth = depth;
        Count = count;
        HasChildren = hasChildren;
        IsSelected = isSelected;
        IsExpanded = isExpanded;
        _actions = actions;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string Tooltip { get; }
    public int Depth { get; }
    public string CountText => Count.ToString();
    public bool HasChildren { get; }
    public bool HasNoChildren => !HasChildren;
    public Thickness IndentMargin => new(Depth * 12, 0, 0, 0);

    [ObservableProperty]
    public partial int Count { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(CountText));

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsHovered { get; set; }

    public bool IsCollapsed => !IsExpanded;
    public bool IsNotHovered => !IsHovered;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(IsCollapsed));
    partial void OnIsHoveredChanged(bool value) => OnPropertyChanged(nameof(IsNotHovered));

    [RelayCommand]
    private void Select() => _actions.Select(Key);

    [RelayCommand]
    private void ToggleExpand() => _actions.ToggleExpand(Key);

    [RelayCommand]
    private Task CreateSubfolderAsync() => _actions.CreateSubfolder(Key);

    [RelayCommand]
    private Task RenameAsync() => _actions.Rename(Key);

    [RelayCommand]
    private Task MoveAsync() => _actions.Move(Key);

    [RelayCommand]
    private Task DeleteAsync() => _actions.Delete(Key);

    [RelayCommand]
    private Task ConvertToVirtualAsync() => _actions.ConvertToVirtual(Key);
}

/// <summary>Callbacks supplied by MainViewModel for a virtual folder row's selection and context menu.</summary>
public sealed record VirtualFolderOptionActions(
    Action<string> Select,
    Action<string> ToggleExpand,
    Func<string, Task> CreateSubfolder,
    Func<string, Task> Rename,
    Func<string, Task> Move,
    Func<string, Task> Delete,
    Func<string, Task> AddSelectionToFolder,
    Func<string, Task> ToggleIncludeInTotals);

/// <summary>Sidebar row for a reference-counted virtual folder (visually distinct from normal folders).</summary>
public sealed partial class VirtualFolderOptionViewModel : ObservableObject
{
    private readonly VirtualFolderOptionActions _actions;

    public VirtualFolderOptionViewModel(
        string key,
        string displayName,
        string fullPath,
        int depth,
        int count,
        bool isSelected,
        bool hasChildren,
        bool isExpanded,
        string badgeText,
        bool includeInTotalsAndAnalysis,
        VirtualFolderOptionActions actions)
    {
        Key = key;
        DisplayName = displayName;
        Tooltip = string.IsNullOrWhiteSpace(fullPath) ? displayName : fullPath;
        Depth = depth;
        Count = count;
        IsSelected = isSelected;
        HasChildren = hasChildren;
        IsExpanded = isExpanded;
        BadgeText = badgeText;
        IncludeInTotalsAndAnalysis = includeInTotalsAndAnalysis;
        _actions = actions;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string Tooltip { get; }
    public int Depth { get; }
    public string BadgeText { get; }
    public string CountText => Count.ToString();
    public bool HasChildren { get; }
    public bool HasNoChildren => !HasChildren;
    public Thickness IndentMargin => new(Depth * 12, 0, 0, 0);

    [ObservableProperty]
    public partial int Count { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(CountText));

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsHovered { get; set; }

    /// <summary>Whether virtual-only links in this folder count toward library totals and default analysis.</summary>
    [ObservableProperty]
    public partial bool IncludeInTotalsAndAnalysis { get; set; }

    public bool IsCollapsed => !IsExpanded;

    /// <summary>Hides the count (then replaced by the quick-add button) while keeping the virtual badge visible.</summary>
    public double CountOpacity => IsHovered ? 0 : 1;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(IsCollapsed));
    partial void OnIsHoveredChanged(bool value) => OnPropertyChanged(nameof(CountOpacity));

    [RelayCommand]
    private void Select() => _actions.Select(Key);

    [RelayCommand]
    private void ToggleExpand() => _actions.ToggleExpand(Key);

    [RelayCommand]
    private Task CreateSubfolderAsync() => _actions.CreateSubfolder(Key);

    [RelayCommand]
    private Task RenameAsync() => _actions.Rename(Key);

    [RelayCommand]
    private Task MoveAsync() => _actions.Move(Key);

    [RelayCommand]
    private Task DeleteAsync() => _actions.Delete(Key);

    [RelayCommand]
    private Task AddSelectionAsync() => _actions.AddSelectionToFolder(Key);

    [RelayCommand]
    private Task ToggleIncludeInTotalsAsync() => _actions.ToggleIncludeInTotals(Key);
}

/// <summary>Folder choice row used by the move-folder dialog.</summary>
public sealed record FolderChoiceOption(string Id, string DisplayName, string Tooltip, Thickness IndentMargin, bool IsVirtual = false)
{
    public bool IsNormal => !IsVirtual;
}
