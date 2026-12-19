using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.Views;

public partial class LinkEditorWindow : Window
{
    private readonly AppServices _services;
    private readonly LinkRecord? _existing;

    public string? SavedLinkId { get; private set; }

    // Parameterless constructor for the XAML designer.
    public LinkEditorWindow()
    {
        InitializeComponent();
        _services = null!;
    }

    public LinkEditorWindow(AppServices services, LinkRecord? existing)
    {
        InitializeComponent();
        _services = services;
        _existing = existing;

        var loc = services.Localization;
        Title = loc.Get(existing is null ? "LinkEditorAddTitle" : "LinkEditorEditTitle");
        HeaderTitle.Text = Title;
        HeaderSubtitle.Text = loc.Get(existing is null ? "LinkEditorSubtitleAdd" : "LinkEditorSubtitleEdit");
        CancelButton.Content = loc.Get("Cancel");
        SaveButton.Content = loc.Get("Save");

        if (existing is not null)
        {
            UrlBox.Text = existing.Url;
            TitleBox.Text = existing.Title;
            FolderBox.Text = existing.FolderPath;
            DescriptionBox.Text = existing.Description;
            TagsBox.Text = string.Join(", ", existing.Tags);
        }

        Opened += (_, _) => UrlBox.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null)
            return;

        var loc = _services.Localization;
        ErrorBanner.IsVisible = false;

        var rawUrl = UrlBox.Text?.Trim() ?? string.Empty;
        if (!UrlNormalizer.TryNormalize(rawUrl, out _, out var uri) || uri is null)
        {
            ShowError(loc.Get("ErrorUrlRequired"));
            UrlBox.Focus();
            return;
        }

        var title = TitleBox.Text?.Trim() ?? string.Empty;
        if (title.Length == 0)
            title = UrlNormalizer.GetDomain(uri.ToString());
        var folder = FolderBox.Text?.Trim() ?? string.Empty;
        var description = DescriptionBox.Text?.Trim() ?? string.Empty;
        var tags = ParseTags(TagsBox.Text);

        SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        try
        {
            if (_existing is null)
            {
                var link = LinkFactory.CreateManual(uri.ToString(), title, folder, description, tags);
                link.TitleCustomized = !string.IsNullOrWhiteSpace(TitleBox.Text);
                var added = await _services.Repository.AddLinkAsync(link, tags);
                if (!added)
                {
                    ShowError(loc.Get("ErrorSaveDuplicate"));
                    return;
                }

                SavedLinkId = link.Id;
            }
            else
            {
                await _services.Repository.UpdateDetailsAsync(
                    _existing.Id,
                    title,
                    uri.ToString(),
                    folder,
                    description,
                    _existing.Summary,
                    _existing.Category,
                    tags);
                SavedLinkId = _existing.Id;
            }

            Close(true);
        }
        catch (InvalidOperationException ex) when (ex.Message == "DUPLICATE_URL")
        {
            ShowError(loc.Get("ErrorSaveDuplicate"));
        }
        catch (Exception ex)
        {
            ShowError(loc.Format("ErrorSaveFailed", ex.Message));
        }
        finally
        {
            SaveButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBanner.IsVisible = true;
    }

    private static List<string> ParseTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        return TagNormalizer.Normalize(raw.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), 10);
    }
}
