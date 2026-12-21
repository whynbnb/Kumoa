using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace Kumoa.ViewModels;

/// <summary>A clickable child-folder card shown in the main view while browsing a folder.</summary>
public sealed class MainFolderCardViewModel
{
    public MainFolderCardViewModel(
        string key,
        string name,
        string path,
        int count,
        string countText,
        bool isVirtual,
        string badgeText,
        Action open)
    {
        Key = key;
        Name = name;
        Path = path;
        Tooltip = string.IsNullOrWhiteSpace(path) ? name : path;
        Count = count;
        CountText = countText;
        IsVirtual = isVirtual;
        BadgeText = badgeText;
        OpenCommand = new RelayCommand(open);
    }

    public string Key { get; }
    public string Name { get; }
    public string Path { get; }
    public string Tooltip { get; }
    public int Count { get; }
    public string CountText { get; }
    public bool IsVirtual { get; }
    public bool IsNormal => !IsVirtual;
    public string BadgeText { get; }
    public ICommand OpenCommand { get; }
}
