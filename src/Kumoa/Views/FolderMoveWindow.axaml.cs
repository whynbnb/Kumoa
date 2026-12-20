using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Models;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class FolderMoveWindow : Window
{
    private readonly AppServices _services;

    public string? SelectedFolderId { get; private set; }

    // Parameterless constructor for the XAML designer.
    public FolderMoveWindow()
    {
        InitializeComponent();
        _services = null!;
    }

    public FolderMoveWindow(
        AppServices services,
        string folderId,
        string folderPath,
        IReadOnlyList<FolderRecord> folders,
        bool isVirtual = false)
    {
        InitializeComponent();
        _services = services;
        var loc = services.Localization;

        Title = loc.Get(isVirtual ? "VirtualFolderMoveTitle" : "FolderMoveTitle");
        HeaderTitle.Text = Title;
        HeaderSubtitle.Text = loc.Format(isVirtual ? "VirtualFolderMoveSubtitleFormat" : "FolderMoveSubtitleFormat", folderPath);
        CancelButton.Content = loc.Get("Cancel");
        MoveButton.Content = loc.Get("FolderMoveAction");

        var childrenByParent = folders
            .GroupBy(f => string.IsNullOrEmpty(f.ParentId) ? string.Empty : f.ParentId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                StringComparer.Ordinal);

        // The folder itself and every descendant are invalid destinations.
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(folderId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!excluded.Add(current))
                continue;
            if (childrenByParent.TryGetValue(current, out var children))
            {
                foreach (var child in children)
                    pending.Push(child.Id);
            }
        }

        var rootLabel = loc.Get(isVirtual ? "VirtualFolderMoveRoot" : "FolderMoveRoot");
        var options = new List<FolderChoiceOption>
        {
            new(string.Empty, rootLabel, rootLabel, new Thickness(0), isVirtual),
        };

        void Append(string parentId, int depth)
        {
            if (!childrenByParent.TryGetValue(parentId, out var children))
                return;
            foreach (var folder in children)
            {
                if (excluded.Contains(folder.Id))
                    continue;
                options.Add(new FolderChoiceOption(
                    folder.Id,
                    folder.Name,
                    folder.Path,
                    new Thickness(depth * 14, 0, 0, 0),
                    isVirtual));
                Append(folder.Id, depth + 1);
            }
        }

        Append(string.Empty, 1);
        FolderList.ItemsSource = options;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnMoveClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null)
            return;
        if (FolderList.SelectedItem is not FolderChoiceOption option)
        {
            ErrorText.Text = _services.Localization.Get("FolderMoveSelectError");
            ErrorBanner.IsVisible = true;
            return;
        }
        SelectedFolderId = option.Id;
        Close(true);
    }
}
