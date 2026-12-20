using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.Views;

public partial class LinkEditorWindow : Window
{
    private readonly AppServices _services;
    private readonly LinkRecord? _existing;
    private ImportPreviewResult? _loadedPreview;
    private string? _previewUrl;
    private CancellationTokenSource? _previewCts;
    private bool _previewBusy;
    private string _autoFilledTitle = string.Empty;
    private string _autoFilledDescription = string.Empty;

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
        else
        {
            PreviewSection.IsVisible = true;
            PreviewSectionTitle.Text = loc.Get("LinkEditorPreviewTitle");
            LoadPageButton.Content = loc.Get("LinkEditorLoadPage");
            AnalyzeButton.Content = loc.Get("LinkEditorAnalyze");
            PreviewSummaryHeading.Text = loc.Get("LinkEditorPreviewSummary");
            UrlBox.TextChanged += OnUrlChanged;
            UpdatePreviewButtons();
        }

        Closed += (_, _) => _previewCts?.Cancel();
        Opened += (_, _) => UrlBox.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async void OnLoadPageClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _previewBusy)
            return;
        if (!TryGetInputUrl(out var uri))
            return;

        var loc = _services.Localization;
        var draft = BuildPreviewDraft(uri);
        var cts = BeginPreviewOperation(loc.Get("LinkEditorLoadingPage"));
        try
        {
            var loaded = await _services.Analysis.LoadImportPreviewAsync(
                draft, BuildAnalysisContext(forcePageFetch: true), cts.Token);
            if (cts.IsCancellationRequested)
                return;

            _loadedPreview = loaded;
            _previewUrl = uri.ToString();
            ApplyLoadedPreviewToUi(loaded, fillFields: true);
            ShowPreviewStatus(loc.Get(loaded.GitHubDmca
                ? "LinkEditorPreviewDmca"
                : loaded.HasLoadedContent ? "LinkEditorPreviewLoaded" : "LinkEditorPreviewNothing"));
            if (!string.IsNullOrWhiteSpace(loaded.Warning))
                ShowPreviewWarning(loaded.Warning);
            else
                HidePreviewWarning();
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog or starting a newer preview cancels the previous request.
        }
        catch (AnalysisFailedException ex)
        {
            ShowError(ex.Message);
            HidePreviewStatus();
        }
        catch (Exception ex)
        {
            ShowError(loc.Format("ErrorPreviewFailedFormat", ex.Message));
            HidePreviewStatus();
        }
        finally
        {
            EndPreviewOperation(cts);
        }
    }

    private async void OnAnalyzeClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _previewBusy)
            return;
        if (!TryGetInputUrl(out var uri))
            return;

        var loc = _services.Localization;
        var provider = _services.ActiveProvider;
        if (provider is null)
        {
            ShowError(loc.Get("LinkEditorNoProvider"));
            return;
        }

        var providerLabel = string.IsNullOrWhiteSpace(provider.Name) ? provider.Model : provider.Name;
        var cts = BeginPreviewOperation(loc.Get("LinkEditorAnalyzing"));
        try
        {
            var loaded = _loadedPreview;
            var sameUrl = _previewUrl is not null &&
                          string.Equals(_previewUrl, uri.ToString(), StringComparison.Ordinal);
            if (loaded is null || !sameUrl)
            {
                ShowPreviewStatus(loc.Get("LinkEditorLoadingPage"));
                var draft = BuildPreviewDraft(uri);
                loaded = await _services.Analysis.LoadImportPreviewAsync(
                    draft, BuildAnalysisContext(), cts.Token);
                if (cts.IsCancellationRequested)
                    return;
                _loadedPreview = loaded;
                _previewUrl = uri.ToString();
                ApplyLoadedPreviewToUi(loaded, fillFields: true);
                if (loaded.GitHubDmca)
                {
                    ShowPreviewStatus(loc.Get("LinkEditorPreviewDmca"));
                    if (!string.IsNullOrWhiteSpace(loaded.Warning))
                        ShowPreviewWarning(loaded.Warning);
                    else
                        HidePreviewWarning();
                    return;
                }
                ShowPreviewStatus(loc.Get("LinkEditorPreviewLoaded"));
                if (!string.IsNullOrWhiteSpace(loaded.Warning))
                    ShowPreviewWarning(loaded.Warning);
                else
                    HidePreviewWarning();
            }
            else if (loaded.GitHubDmca)
            {
                ShowPreviewStatus(loc.Get("LinkEditorPreviewDmca"));
                if (!string.IsNullOrWhiteSpace(loaded.Warning))
                    ShowPreviewWarning(loaded.Warning);
                return;
            }

            loaded = loaded with { Draft = BuildPreviewDraft(uri) };
            _loadedPreview = loaded;
            ShowPreviewStatus(loc.Format("LinkEditorAnalyzingWithProviderFormat", providerLabel));
            var analyzed = await _services.Analysis.AnalyzeImportPreviewAsync(
                loaded, provider, BuildAnalysisContext(), cts.Token);
            if (cts.IsCancellationRequested)
                return;

            _loadedPreview = analyzed;
            ApplyLoadedPreviewToUi(analyzed, fillFields: false);
            ShowPreviewStatus(loc.Format("LinkEditorPreviewAnalyzedFormat", providerLabel));
            if (!string.IsNullOrWhiteSpace(analyzed.Warning))
                ShowPreviewWarning(analyzed.Warning);
            else
                HidePreviewWarning();
            ErrorBanner.IsVisible = false;
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog or starting a newer preview cancels the previous request.
        }
        catch (AnalysisFailedException ex)
        {
            ShowError(ex.Message);
            ShowPreviewStatus(loc.Get("LinkEditorPreviewAnalyzeFailed"));
        }
        catch (Exception ex)
        {
            ShowError(loc.Format("ErrorPreviewFailedFormat", ex.Message));
            ShowPreviewStatus(loc.Get("LinkEditorPreviewAnalyzeFailed"));
        }
        finally
        {
            EndPreviewOperation(cts);
        }
    }

    private void OnUrlChanged(object? sender, TextChangedEventArgs e)
    {
        if (_services is null || _previewUrl is null)
            return;
        var raw = UrlBox.Text?.Trim() ?? string.Empty;
        var current = UrlNormalizer.TryNormalize(raw, out _, out var parsed) && parsed is not null
            ? parsed.ToString()
            : string.Empty;
        if (string.Equals(current, _previewUrl, StringComparison.Ordinal))
            return;

        if (_autoFilledTitle.Length > 0 &&
            string.Equals(TitleBox.Text?.Trim(), _autoFilledTitle, StringComparison.Ordinal))
        {
            TitleBox.Text = string.Empty;
        }
        if (_autoFilledDescription.Length > 0 &&
            string.Equals(DescriptionBox.Text?.Trim(), _autoFilledDescription, StringComparison.Ordinal))
        {
            DescriptionBox.Text = string.Empty;
        }
        _autoFilledTitle = string.Empty;
        _autoFilledDescription = string.Empty;
        _loadedPreview = null;
        _previewUrl = null;
        PreviewContentPanel.IsVisible = false;
        PreviewPageSection.IsVisible = false;
        PreviewDivider.IsVisible = false;
        PreviewAnalysisSection.IsVisible = false;
        PreviewStatusBanner.IsVisible = false;
        PreviewWarningBanner.IsVisible = false;
        UpdatePreviewButtons();
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _previewBusy)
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

        var rawTitle = TitleBox.Text?.Trim() ?? string.Empty;
        var title = rawTitle.Length == 0 ? UrlNormalizer.GetDomain(uri.ToString()) : rawTitle;
        var folder = FolderBox.Text?.Trim() ?? string.Empty;
        var description = DescriptionBox.Text?.Trim() ?? string.Empty;
        var tags = ParseTags(TagsBox.Text);
        var preview = _previewUrl is not null &&
                      string.Equals(_previewUrl, uri.ToString(), StringComparison.Ordinal)
            ? _loadedPreview
            : null;

        SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        if (_existing is null)
        {
            LoadPageButton.IsEnabled = false;
            AnalyzeButton.IsEnabled = false;
        }
        try
        {
            if (_existing is null)
            {
                var link = LinkFactory.CreateManual(uri.ToString(), title, folder, description, tags);
                link.TitleCustomized = rawTitle.Length > 0 &&
                                       !(_autoFilledTitle.Length > 0 &&
                                         string.Equals(rawTitle, _autoFilledTitle, StringComparison.Ordinal));
                var added = await _services.Repository.AddLinkAsync(link, tags);
                if (!added)
                {
                    ShowError(loc.Get("ErrorSaveDuplicate"));
                    return;
                }

                SavedLinkId = link.Id;
                if (preview is not null)
                    await ApplyPreviewToSavedLinkAsync(link, preview);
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
            CancelButton.IsEnabled = true;
            if (_existing is null)
                UpdatePreviewButtons();
            else
                SaveButton.IsEnabled = true;
        }
    }

    private async Task ApplyPreviewToSavedLinkAsync(LinkRecord link, ImportPreviewResult preview)
    {
        try
        {
            if (preview.GitHubDmca)
            {
                await _services.Repository.MarkGitHubDmcaAsync(link.Id);
                return;
            }
            if (preview.Repo is not null)
                await _services.Repository.UpdateGitHubAsync(link.Id, preview.Repo);
            if (preview.Page is not null)
                await _services.Repository.AddPageSnapshotAsync(link.Id, link.Url, preview.Page);
            if (preview.Analysis is { } analysis)
            {
                await _services.Repository.UpdateAnalysisSuccessAsync(
                    link.Id,
                    analysis.Summary,
                    analysis.Category,
                    analysis.Tags,
                    preview.ProviderName,
                    preview.Model);
            }
        }
        catch
        {
            // The bookmark itself is saved; optional preview metadata is best-effort.
        }
    }

    private bool TryGetInputUrl(out Uri uri)
    {
        uri = null!;
        var raw = UrlBox.Text?.Trim() ?? string.Empty;
        if (!UrlNormalizer.TryNormalize(raw, out _, out var parsed) || parsed is null)
        {
            ShowError(_services.Localization.Get("ErrorUrlRequired"));
            UrlBox.Focus();
            return false;
        }
        ErrorBanner.IsVisible = false;
        uri = parsed;
        return true;
    }

    private LinkRecord BuildPreviewDraft(Uri uri)
    {
        var rawTitle = TitleBox.Text?.Trim() ?? string.Empty;
        var title = rawTitle.Length == 0 ? UrlNormalizer.GetDomain(uri.ToString()) : rawTitle;
        var folder = FolderBox.Text?.Trim() ?? string.Empty;
        var description = DescriptionBox.Text?.Trim() ?? string.Empty;
        var tags = ParseTags(TagsBox.Text);
        var link = LinkFactory.CreateManual(uri.ToString(), title, folder, description, tags);
        link.TitleCustomized = rawTitle.Length > 0 &&
                               !(_autoFilledTitle.Length > 0 &&
                                 string.Equals(rawTitle, _autoFilledTitle, StringComparison.Ordinal));
        return link;
    }

    private AnalysisContext BuildAnalysisContext(bool forcePageFetch = false) => new(
        _services.Localization.CurrentLanguage,
        _services.Settings.GitHubToken,
        forcePageFetch || _services.Settings.FetchPageMetadata,
        _services.NetworkProxy,
        _services.Settings.CustomAnalysisPrompt,
        _services.Settings.AnalysisCategories,
        UseBrowserRender: _services.Settings.BrowserRenderFallback);

    private void ApplyLoadedPreviewToUi(ImportPreviewResult result, bool fillFields)
    {
        var loc = _services.Localization;
        string loadedTitle;
        string fieldDescription;
        string displayDescription;
        var meta = string.Empty;

        if (result.Repo is { } repo)
        {
            loadedTitle = repo.FullName;
            fieldDescription = repo.Description ?? string.Empty;
            displayDescription = string.IsNullOrWhiteSpace(repo.Description)
                ? loc.Get("DetailGitHubDescriptionEmpty")
                : repo.Description;
            var language = string.IsNullOrWhiteSpace(repo.Language) ? "—" : repo.Language;
            meta = loc.Format("LinkEditorPreviewRepositoryMetaFormat", repo.Stars, language);
        }
        else if (result.Page is { } page)
        {
            loadedTitle = !string.IsNullOrWhiteSpace(page.Title) ? page.Title : page.SiteName;
            fieldDescription = page.Description ?? string.Empty;
            displayDescription = fieldDescription;
            var method = PageFetchMethods.Normalize(page.FetchMethod);
            var methodLabel = method switch
            {
                PageFetchMethods.Http => loc.Get("SnapshotMethodHttp"),
                PageFetchMethods.Cdp => loc.Get("SnapshotMethodCdp"),
                _ => method,
            };
            meta = loc.Format("LinkEditorPreviewPageMetaFormat", methodLabel);
        }
        else
        {
            loadedTitle = string.Empty;
            fieldDescription = string.Empty;
            displayDescription = string.Empty;
        }

        PreviewContentPanel.IsVisible = result.HasLoadedContent || result.Analysis is not null;
        PreviewPageSection.IsVisible = result.HasLoadedContent;
        PreviewPageTitleText.Text = loadedTitle;
        PreviewPageTitleText.IsVisible = !string.IsNullOrWhiteSpace(loadedTitle);
        PreviewPageDescriptionText.Text = displayDescription;
        PreviewPageDescriptionText.IsVisible = !string.IsNullOrWhiteSpace(displayDescription);
        PreviewPageMetaText.Text = meta;
        PreviewPageMetaText.IsVisible = !string.IsNullOrWhiteSpace(meta);

        if (fillFields)
        {
            if (!string.IsNullOrWhiteSpace(loadedTitle) && IsAutoFillable(TitleBox.Text, _autoFilledTitle))
            {
                TitleBox.Text = loadedTitle;
                _autoFilledTitle = loadedTitle;
            }
            if (!string.IsNullOrWhiteSpace(fieldDescription) && IsAutoFillable(DescriptionBox.Text, _autoFilledDescription))
            {
                DescriptionBox.Text = fieldDescription;
                _autoFilledDescription = fieldDescription;
            }
        }

        var analysis = result.Analysis;
        PreviewAnalysisSection.IsVisible = analysis is not null;
        PreviewDivider.IsVisible = PreviewPageSection.IsVisible && analysis is not null;
        if (analysis is not null)
        {
            PreviewSummaryText.Text = analysis.Summary;
            PreviewCategoryText.Text = loc.Format("LinkEditorPreviewCategoryFormat", analysis.Category);
            PreviewTagsText.Text = loc.Format("LinkEditorPreviewTagsFormat", string.Join(", ", analysis.Tags));
        }
    }

    private static bool IsAutoFillable(string? current, string autoFilled)
    {
        var trimmed = current?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ||
               (autoFilled.Length > 0 && string.Equals(trimmed, autoFilled, StringComparison.Ordinal));
    }

    private CancellationTokenSource BeginPreviewOperation(string status)
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        _previewBusy = true;
        UpdatePreviewButtons();
        ShowPreviewStatus(status);
        ErrorBanner.IsVisible = false;
        return cts;
    }

    private void EndPreviewOperation(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_previewCts, cts))
        {
            _previewCts = null;
            _previewBusy = false;
        }
        cts.Dispose();
        UpdatePreviewButtons();
    }

    private void UpdatePreviewButtons()
    {
        if (_existing is not null)
            return;
        LoadPageButton.IsEnabled = !_previewBusy;
        AnalyzeButton.IsEnabled = !_previewBusy && _loadedPreview?.GitHubDmca != true;
        SaveButton.IsEnabled = !_previewBusy;
    }

    private void ShowPreviewStatus(string message)
    {
        PreviewStatusText.Text = message;
        PreviewStatusBanner.IsVisible = true;
    }

    private void HidePreviewStatus() => PreviewStatusBanner.IsVisible = false;

    private void ShowPreviewWarning(string message)
    {
        PreviewWarningText.Text = message;
        PreviewWarningBanner.IsVisible = true;
    }

    private void HidePreviewWarning() => PreviewWarningBanner.IsVisible = false;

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
