using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Models;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

/// <summary>Generic folder chooser used when moving selected links to a folder.</summary>
public partial class FolderPickerWindow : Window
{
    private readonly AppServices _services;

    public string? SelectedFolderId { get; private set; }

    // Parameterless constructor for the XAML designer.
    public FolderPickerWindow()
    {
        InitializeComponent();
        _services = null!;
    }

    public FolderPickerWindow(
        AppServices services,
        string title,
        string subtitle,
        string confirmText,
        string rootLabel,
        IReadOnlyList<FolderRecord> folders,
        bool isVirtual = false,
        bool includeRoot = true)
    {
        InitializeComponent();
        _services = services;
        var loc = services.Localization;

        Title = title;
        HeaderTitle.Text = title;
        HeaderSubtitle.Text = subtitle;
        CancelButton.Content = loc.Get("Cancel");
        ConfirmButton.Content = confirmText;

        var childrenByParent = folders
            .GroupBy(f => string.IsNullOrEmpty(f.ParentId) ? string.Empty : f.ParentId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                StringComparer.Ordinal);

        var options = new List<FolderChoiceOption>();
        if (includeRoot)
            options.Add(new FolderChoiceOption(string.Empty, rootLabel, rootLabel, new Thickness(0), isVirtual));

        void Append(string parentId, int depth)
        {
            if (!childrenByParent.TryGetValue(parentId, out var children))
                return;
            foreach (var folder in children)
            {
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
        FolderList.SelectedIndex = options.Count > 0 ? 0 : -1;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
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
