using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Services;

namespace Kumoa.Views;

public partial class FolderNameWindow : Window
{
    private readonly AppServices _services;

    public string? FolderName { get; private set; }

    // Parameterless constructor for the XAML designer.
    public FolderNameWindow()
    {
        InitializeComponent();
        _services = null!;
    }

    public FolderNameWindow(AppServices services, string? initialName, string? contextPath)
    {
        InitializeComponent();
        _services = services;
        var loc = services.Localization;
        var isRename = initialName is not null;

        Title = loc.Get(isRename ? "FolderRenameTitle" : "FolderNewTitle");
        HeaderTitle.Text = Title;
        if (isRename)
        {
            HeaderSubtitle.Text = loc.Format(
                "FolderRenameSubtitleFormat",
                string.IsNullOrWhiteSpace(contextPath) ? initialName! : contextPath!);
            NameBox.Text = initialName;
        }
        else
        {
            HeaderSubtitle.Text = string.IsNullOrWhiteSpace(contextPath)
                ? loc.Get("FolderNewSubtitleRoot")
                : loc.Format("FolderNewSubtitleFormat", contextPath!);
        }

        NameLabel.Text = loc.Get("FolderNameLabel");
        CancelButton.Content = loc.Get("Cancel");
        SaveButton.Content = loc.Get("Save");

        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null)
            return;
        var name = NameBox.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ErrorText.Text = _services.Localization.Get("FolderNameRequired");
            ErrorBanner.IsVisible = true;
            NameBox.Focus();
            return;
        }
        FolderName = name;
        Close(true);
    }
}
