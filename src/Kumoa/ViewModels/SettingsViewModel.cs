using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Configuration;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Kumoa.Services;

namespace Kumoa.ViewModels;

public sealed partial class ProviderCardViewModel : ObservableObject
{
    private static readonly Color[] Palette =
    [
        Color.Parse("#5B7CFA"), Color.Parse("#E08A3C"), Color.Parse("#3BA7C9"), Color.Parse("#C7659A"),
        Color.Parse("#8B6FE0"), Color.Parse("#D4A03C"), Color.Parse("#D46B5E"), Color.Parse("#4E8FB8"),
    ];

    public ProviderCardViewModel(LlmProviderConfig config, bool isActive)
    {
        Id = config.Id;
        Name = config.Name;
        Model = config.Model;
        BaseUrl = config.BaseUrl;
        IsActive = isActive;

        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(string.IsNullOrEmpty(config.Name) ? config.Id : config.Name);
        var color = Palette[(hash & 0x7FFFFFFF) % Palette.Length];
        AvatarForeground = new SolidColorBrush(color);
        AvatarBackground = new SolidColorBrush(Color.FromArgb(42, color.R, color.G, color.B));
        Monogram = string.IsNullOrWhiteSpace(config.Name) ? "?" : config.Name.Trim()[..1].ToUpperInvariant();
    }

    public string Id { get; }
    public string Monogram { get; }
    public IBrush AvatarForeground { get; }
    public IBrush AvatarBackground { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Model { get; set; }

    [ObservableProperty]
    public partial string BaseUrl { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    public string BaseUrlDisplay
    {
        get
        {
            if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri))
                return BaseUrl;
            var path = uri.AbsolutePath.TrimEnd('/');
            return $"{uri.Host}{path}";
        }
    }
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly LocalizationService _loc;
    private bool _initializingSettings;
    private bool _suppressProviderSelection;
    private bool _loadingEditor;
    private string _selectedTab = "general";

    public SettingsViewModel(AppServices services)
    {
        _services = services;
        _loc = services.Localization;

        _initializingSettings = true;
        AutoAnalyze = services.Settings.AutoAnalyzeAfterImport;
        FocusImportedLink = services.Settings.FocusImportedLink;
        UseNativeTitleBar = services.Settings.UseNativeTitleBar;
        FetchPageMetadata = services.Settings.FetchPageMetadata;
        BrowserRenderFallback = services.Settings.BrowserRenderFallback;
        GitHubTokenInput = services.Settings.GitHubToken;
        HasSavedGitHubToken = !string.IsNullOrWhiteSpace(services.Settings.GitHubToken);
        ProxyUrlInput = services.Settings.ProxyUrl;
        ProxyEnabledInput = services.Settings.ProxyEnabled;
        ProxyPriorityInput = ProxyPriorities.Normalize(services.Settings.ProxyPriority);
        ProxyBypassLocal = services.Settings.ProxyBypassLocal;
        HasSavedProxy = IsProxyActive(services.Settings);
        CustomCategoriesText = string.Join(Environment.NewLine, services.Settings.AnalysisCategories);
        CustomPromptText = services.Settings.CustomAnalysisPrompt;
        AnalysisConcurrencyInput = services.Settings.AnalysisConcurrency.ToString(CultureInfo.InvariantCulture);
        GitHubConcurrencyInput = services.Settings.GitHubConcurrency.ToString(CultureInfo.InvariantCulture);
        _initializingSettings = false;

        RefreshProviderCards(selectId: services.ActiveProvider?.Id);
        if (SelectedProviderCard is not null)
            LoadEditor(SelectedProviderCard);
        RaiseEditorState();

        _services.SettingsChanged += OnExternalSettingsChanged;
    }

    public LocalizationService Loc => _loc;
    public ObservableCollection<ProviderCardViewModel> ProviderCards { get; } = [];

    public Func<string, Task<bool>>? ConfirmDeleteAsync { get; set; }
    public Func<string, Task<string?>>? PickConfigExportPath { get; set; }
    public Func<Task<string?>>? PickConfigImportPath { get; set; }
    public Func<string, string, Task<bool>>? ConfirmConfigImportAsync { get; set; }
    /// <summary>Prompts for the master-lock password (true = export/set with confirmation, false = import/unlock).</summary>
    public Func<bool, string?, Task<string?>>? RequestConfigMasterPassword { get; set; }
    public event EventHandler? CloseRequested;
    public event EventHandler? AboutRequested;

    // ---------------------------------------------------------------------
    // Tabs
    // ---------------------------------------------------------------------

    public bool IsGeneralTab => _selectedTab == "general";
    public bool IsProvidersTab => _selectedTab == "providers";
    public bool IsNetworkTab => _selectedTab == "network";
    public bool IsGitHubTab => _selectedTab == "github";
    public bool IsConfigTab => _selectedTab == "config";

    public string PageTitle => _selectedTab switch
    {
        "providers" => _loc.Get("SettingsProvidersTitle"),
        "network" => _loc.Get("ProxyTitle"),
        "github" => _loc.Get("GitHubTitle"),
        "config" => _loc.Get("ConfigSectionTitle"),
        _ => _loc.Get("SettingsGeneralTitle"),
    };

    public string PageSubtitle => _selectedTab switch
    {
        "providers" => _loc.Get("SettingsProvidersSubtitle"),
        "network" => _loc.Get("ProxySubtitle"),
        "github" => _loc.Get("GitHubSubtitle"),
        "config" => _loc.Get("ConfigSectionSubtitle"),
        _ => _loc.Get("SettingsGeneralSubtitle"),
    };

    public string PageTip => _selectedTab switch
    {
        "providers" => _loc.Get("SettingsProvidersTip"),
        "network" => _loc.Get("ProxyScopeHint"),
        "github" => _loc.Get("GitHubLinkHint"),
        "config" => _loc.Get("ConfigSectionHint"),
        _ => _loc.Get("SettingsGeneralTip"),
    };

    [RelayCommand]
    private void SelectTab(string tab)
    {
        if (tab is not ("general" or "providers" or "network" or "github" or "config"))
            return;
        _selectedTab = tab;
        OnPropertyChanged(nameof(IsGeneralTab));
        OnPropertyChanged(nameof(IsProvidersTab));
        OnPropertyChanged(nameof(IsNetworkTab));
        OnPropertyChanged(nameof(IsGitHubTab));
        OnPropertyChanged(nameof(IsConfigTab));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageSubtitle));
        OnPropertyChanged(nameof(PageTip));
    }

    [RelayCommand]
    private void OpenAbout() => AboutRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Done()
    {
        SaveAnalysisPreferences();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    // ---------------------------------------------------------------------
    // General: analysis preferences (fixed categories & custom prompt)
    // ---------------------------------------------------------------------

    [ObservableProperty]
    public partial string CustomCategoriesText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CustomPromptText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AnalysisConcurrencyInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GitHubConcurrencyInput { get; set; } = string.Empty;

    /// <summary>Persists the analysis preference text boxes; called on focus loss and when closing settings.</summary>
    public void SaveAnalysisPreferences()
    {
        var categories = CustomCategoriesText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();
        var prompt = CustomPromptText.Trim();
        if (prompt.Length > 4000)
            prompt = prompt[..4000];

        var aiValid = int.TryParse(AnalysisConcurrencyInput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var aiConcurrency) &&
                      aiConcurrency is >= 1 and <= 8;
        var gitHubValid = int.TryParse(GitHubConcurrencyInput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var gitHubConcurrency) &&
                          gitHubConcurrency is >= 1 and <= 8;
        if (!aiValid || !gitHubValid)
        {
            AnalysisConcurrencyInput = _services.Settings.AnalysisConcurrency.ToString(CultureInfo.InvariantCulture);
            GitHubConcurrencyInput = _services.Settings.GitHubConcurrency.ToString(CultureInfo.InvariantCulture);
            ShowSettingsError(_loc.Get("ValidationConcurrencyRange"));
            aiConcurrency = _services.Settings.AnalysisConcurrency;
            gitHubConcurrency = _services.Settings.GitHubConcurrency;
        }

        var concurrencyChanged = aiConcurrency != _services.Settings.AnalysisConcurrency ||
                                 gitHubConcurrency != _services.Settings.GitHubConcurrency;
        var preferencesChanged = !categories.SequenceEqual(_services.Settings.AnalysisCategories, StringComparer.OrdinalIgnoreCase) ||
                                 !string.Equals(prompt, _services.Settings.CustomAnalysisPrompt, StringComparison.Ordinal);
        if (!preferencesChanged && !concurrencyChanged)
            return;

        UpdateSettingsSafely(s =>
        {
            s.AnalysisCategories = categories;
            s.CustomAnalysisPrompt = prompt;
            s.AnalysisConcurrency = aiConcurrency;
            s.GitHubConcurrency = gitHubConcurrency;
        });
    }

    // ---------------------------------------------------------------------
    // General
    // ---------------------------------------------------------------------

    [ObservableProperty]
    public partial bool AutoAnalyze { get; set; }

    [ObservableProperty]
    public partial bool FocusImportedLink { get; set; } = true;

    [ObservableProperty]
    public partial bool UseNativeTitleBar { get; set; }

    [ObservableProperty]
    public partial bool FetchPageMetadata { get; set; }

    [ObservableProperty]
    public partial bool BrowserRenderFallback { get; set; }

    public bool IsChinese => _loc.CurrentLanguage == LocalizationService.Chinese;
    public bool IsEnglish => !IsChinese;

    public bool IsThemeSystem => _services.Settings.Theme == "System";
    public bool IsThemeLight => _services.Settings.Theme == "Light";
    public bool IsThemeDark => _services.Settings.Theme == "Dark";

    partial void OnAutoAnalyzeChanged(bool value)
    {
        if (_initializingSettings)
            return;
        UpdateSettingsSafely(s => s.AutoAnalyzeAfterImport = value);
    }

    partial void OnFocusImportedLinkChanged(bool value)
    {
        if (_initializingSettings)
            return;
        UpdateSettingsSafely(s => s.FocusImportedLink = value);
    }

    partial void OnUseNativeTitleBarChanged(bool value)
    {
        if (_initializingSettings)
            return;
        UpdateSettingsSafely(s => s.UseNativeTitleBar = value);
    }

    partial void OnFetchPageMetadataChanged(bool value)
    {
        if (_initializingSettings)
            return;
        UpdateSettingsSafely(s => s.FetchPageMetadata = value);
    }

    partial void OnBrowserRenderFallbackChanged(bool value)
    {
        if (_initializingSettings)
            return;
        UpdateSettingsSafely(s => s.BrowserRenderFallback = value);
    }

    [RelayCommand]
    private void SetLanguage(string language)
    {
        if (language == _loc.CurrentLanguage)
            return;
        UpdateSettingsSafely(_ => _services.SetLanguage(language));
    }

    [RelayCommand]
    private void SetTheme(string theme)
    {
        if (_services.Settings.Theme == theme)
            return;
        UpdateSettingsSafely(_ => _services.SetTheme(theme));
    }

    private void UpdateSettingsSafely(Action<SettingsModel> action)
    {
        try
        {
            _services.UpdateSettings(action);
        }
        catch (Exception ex)
        {
            ShowSettingsError(ex.Message);
        }
    }

    private void ShowSettingsError(string detail)
    {
        GeneralStatusMessage = _loc.Format("ToastSettingsSaveFailed", detail);
        GeneralStatusIsError = true;
        HasGeneralStatus = true;
    }

    [ObservableProperty]
    public partial string GeneralStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool GeneralStatusIsError { get; set; }

    [ObservableProperty]
    public partial bool HasGeneralStatus { get; set; }

    // ---------------------------------------------------------------------
    // Provider cards & editor
    // ---------------------------------------------------------------------

    [ObservableProperty]
    public partial ProviderCardViewModel? SelectedProviderCard { get; set; }

    [ObservableProperty]
    public partial bool IsAddingNew { get; set; }

    [ObservableProperty]
    public partial string EditorName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorBaseUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorModel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorTemperature { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorContextLength { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasEditorError { get; set; }

    [ObservableProperty]
    public partial string EditorStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool EditorStatusIsError { get; set; }

    [ObservableProperty]
    public partial bool HasEditorStatus { get; set; }

    [ObservableProperty]
    public partial string EditorTestMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasEditorTestResult { get; set; }

    [ObservableProperty]
    public partial bool EditorTestSucceeded { get; set; }

    [ObservableProperty]
    public partial bool IsTestingProvider { get; set; }

    [ObservableProperty]
    public partial bool IsEditorVisible { get; set; }

    public bool HasProviders => ProviderCards.Count > 0;
    public bool HasNoProviders => ProviderCards.Count == 0;
    public bool IsEditorHidden => !IsEditorVisible;
    public bool EditorTestFailed => !EditorTestSucceeded;
    public string EditorTitle => _loc.Get(IsAddingNew ? "ProviderNewTitle" : "ProviderEditTitle");
    public bool CanDeleteProvider => !IsAddingNew && SelectedProviderCard is not null;
    public bool CanSetActiveProvider => !IsAddingNew && SelectedProviderCard is { IsActive: false };
    public bool ShowActiveBadge => !IsAddingNew && SelectedProviderCard is { IsActive: true };
    public string ProviderCountText => ProviderCards.Count.ToString();
    public string TestButtonText => _loc.Get(IsTestingProvider ? "ProviderTesting" : "ProviderTest");

    partial void OnIsAddingNewChanged(bool value) => RaiseEditorState();
    partial void OnIsTestingProviderChanged(bool value) => OnPropertyChanged(nameof(TestButtonText));
    partial void OnIsEditorVisibleChanged(bool value) => OnPropertyChanged(nameof(IsEditorHidden));
    partial void OnEditorTestSucceededChanged(bool value) => OnPropertyChanged(nameof(EditorTestFailed));

    partial void OnSelectedProviderCardChanged(ProviderCardViewModel? value)
    {
        if (_suppressProviderSelection)
            return;

        if (value is not null)
        {
            IsAddingNew = false;
            LoadEditor(value);
            ClearEditorFeedback();
        }
        else if (!IsAddingNew)
        {
            LoadEditor(null);
        }

        RaiseEditorState();
    }

    partial void OnEditorNameChanged(string value) => OnEditorFieldChanged();
    partial void OnEditorBaseUrlChanged(string value) => OnEditorFieldChanged();
    partial void OnEditorApiKeyChanged(string value) => OnEditorFieldChanged();
    partial void OnEditorModelChanged(string value) => OnEditorFieldChanged();
    partial void OnEditorTemperatureChanged(string value) => OnEditorFieldChanged();
    partial void OnEditorContextLengthChanged(string value) => OnEditorFieldChanged();

    private void OnEditorFieldChanged()
    {
        if (_loadingEditor)
            return;
        if (HasEditorError)
        {
            EditorError = string.Empty;
            HasEditorError = false;
        }

        if (HasEditorStatus)
        {
            EditorStatusMessage = string.Empty;
            HasEditorStatus = false;
        }

        if (HasEditorTestResult)
        {
            EditorTestMessage = string.Empty;
            HasEditorTestResult = false;
        }
    }

    private void RaiseEditorState()
    {
        IsEditorVisible = IsAddingNew || SelectedProviderCard is not null;
        OnPropertyChanged(nameof(IsEditorHidden));
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(CanDeleteProvider));
        OnPropertyChanged(nameof(CanSetActiveProvider));
        OnPropertyChanged(nameof(ShowActiveBadge));
        OnPropertyChanged(nameof(HasProviders));
        OnPropertyChanged(nameof(HasNoProviders));
        OnPropertyChanged(nameof(ProviderCountText));
    }

    private void RefreshProviderCards(string? selectId)
    {
        _suppressProviderSelection = true;
        ProviderCards.Clear();
        foreach (var provider in _services.Providers.Providers)
        {
            ProviderCards.Add(new ProviderCardViewModel(provider, provider.Id == _services.Settings.ActiveProviderId));
        }

        SelectedProviderCard = ProviderCards.FirstOrDefault(c => c.Id == selectId) ?? ProviderCards.FirstOrDefault();
        _suppressProviderSelection = false;
        RaiseEditorState();
    }

    private void LoadEditor(ProviderCardViewModel? card)
    {
        _loadingEditor = true;
        if (card is null)
        {
            EditorName = string.Empty;
            EditorBaseUrl = string.Empty;
            EditorApiKey = string.Empty;
            EditorModel = string.Empty;
            EditorTemperature = string.Empty;
            EditorContextLength = string.Empty;
        }
        else
        {
            var config = _services.Providers.Providers.FirstOrDefault(p => p.Id == card.Id);
            EditorName = card.Name;
            EditorBaseUrl = card.BaseUrl;
            EditorApiKey = config?.ApiKey ?? string.Empty;
            EditorModel = card.Model;
            EditorTemperature = config?.Temperature?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            EditorContextLength = config?.ContextLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        }

        _loadingEditor = false;
    }

    private void ClearEditorFeedback()
    {
        EditorError = string.Empty;
        HasEditorError = false;
        EditorStatusMessage = string.Empty;
        HasEditorStatus = false;
        EditorTestMessage = string.Empty;
        HasEditorTestResult = false;
    }

    [RelayCommand]
    private void AddProvider()
    {
        _suppressProviderSelection = true;
        SelectedProviderCard = null;
        _suppressProviderSelection = false;

        _loadingEditor = true;
        EditorName = string.Empty;
        EditorBaseUrl = string.Empty;
        EditorApiKey = string.Empty;
        EditorModel = string.Empty;
        EditorTemperature = string.Empty;
        EditorContextLength = string.Empty;
        _loadingEditor = false;

        IsAddingNew = true;
        ClearEditorFeedback();
        RaiseEditorState();
    }

    [RelayCommand]
    private void SaveProvider()
    {
        var draft = BuildDraft();
        if (!ValidateDraft(draft))
            return;

        var activeId = _services.Settings.ActiveProviderId;
        if (IsAddingNew)
        {
            _services.Providers.Providers.Add(draft);
            if (string.IsNullOrWhiteSpace(activeId) || !_services.Providers.Providers.Any(p => p.Id == activeId))
                activeId = draft.Id;
        }
        else
        {
            var existing = _services.Providers.Providers.FirstOrDefault(p => p.Id == draft.Id);
            if (existing is null)
            {
                _services.Providers.Providers.Add(draft);
            }
            else
            {
                existing.Name = draft.Name;
                existing.BaseUrl = draft.BaseUrl;
                existing.ApiKey = draft.ApiKey;
                existing.Model = draft.Model;
                existing.Temperature = draft.Temperature;
                existing.ContextLength = draft.ContextLength;
            }

            if (string.IsNullOrWhiteSpace(activeId) || !_services.Providers.Providers.Any(p => p.Id == activeId))
                activeId = draft.Id;
        }

        try
        {
            if (activeId != _services.Settings.ActiveProviderId)
                _services.UpdateSettings(s => s.ActiveProviderId = activeId);
            _services.SaveProviders();
        }
        catch (Exception ex)
        {
            EditorError = _loc.Format("ErrorSaveFailed", ex.Message);
            HasEditorError = true;
            return;
        }

        IsAddingNew = false;
        RefreshProviderCards(draft.Id);
        LoadEditor(SelectedProviderCard);
        ClearEditorFeedback();
        EditorStatusMessage = _loc.Get("ProviderSavedToast");
        EditorStatusIsError = false;
        HasEditorStatus = true;
        RaiseEditorState();
    }

    [RelayCommand]
    private void SetActiveProvider()
    {
        if (SelectedProviderCard is null || IsAddingNew)
            return;

        var id = SelectedProviderCard.Id;
        try
        {
            _services.UpdateSettings(s => s.ActiveProviderId = id);
        }
        catch (Exception ex)
        {
            EditorError = _loc.Format("ErrorSaveFailed", ex.Message);
            HasEditorError = true;
            return;
        }

        foreach (var card in ProviderCards)
            card.IsActive = card.Id == id;
        EditorStatusMessage = _loc.Get("ProviderActiveSetToast");
        EditorStatusIsError = false;
        HasEditorStatus = true;
        RaiseEditorState();
    }

    [RelayCommand]
    private async Task DeleteProviderAsync()
    {
        if (SelectedProviderCard is null || IsAddingNew)
            return;

        var card = SelectedProviderCard;
        if (ConfirmDeleteAsync is not null && !await ConfirmDeleteAsync(card.Name))
            return;

        var index = ProviderCards.IndexOf(card);
        var wasActive = _services.Settings.ActiveProviderId == card.Id || card.IsActive;
        _services.Providers.Providers.RemoveAll(p => p.Id == card.Id);

        string? nextActiveId = null;
        if (wasActive)
        {
            var next = _services.Providers.Providers.FirstOrDefault();
            nextActiveId = next?.Id ?? string.Empty;
        }

        try
        {
            if (nextActiveId is not null)
                _services.UpdateSettings(s => s.ActiveProviderId = nextActiveId);
            _services.SaveProviders();
        }
        catch (Exception ex)
        {
            EditorError = _loc.Format("ErrorSaveFailed", ex.Message);
            HasEditorError = true;
            return;
        }

        var nextSelection = _services.Providers.Providers.Count == 0
            ? null
            : _services.Providers.Providers[Math.Clamp(index, 0, _services.Providers.Providers.Count - 1)].Id;
        IsAddingNew = false;
        RefreshProviderCards(nextSelection);
        LoadEditor(SelectedProviderCard);
        ClearEditorFeedback();
        EditorStatusMessage = _loc.Get("ProviderDeletedToast");
        EditorStatusIsError = false;
        HasEditorStatus = true;
        RaiseEditorState();
    }

    [RelayCommand]
    private async Task TestProviderAsync()
    {
        var draft = BuildDraft();
        if (!ValidateDraft(draft))
            return;

        IsTestingProvider = true;
        HasEditorTestResult = false;
        EditorTestMessage = string.Empty;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var result = await _services.Analyzer.TestAsync(draft, _services.NetworkProxy, _loc.IsChinese, timeout.Token);
            EditorTestSucceeded = result.Success;
            if (result.Success)
            {
                var message = _loc.Format("ProviderTestSuccessFormat", (long)result.Elapsed.TotalMilliseconds);
                var reply = result.Reply.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (reply.Length > 60)
                    reply = reply[..60] + "…";
                if (reply.Length > 0)
                    message += " · " + _loc.Format("ProviderTestReplyFormat", reply);
                EditorTestMessage = message;
            }
            else
            {
                EditorTestMessage = result.Message;
            }

            HasEditorTestResult = true;
        }
        catch (OperationCanceledException)
        {
            EditorTestSucceeded = false;
            EditorTestMessage = LlmErrors.Describe(new LlmRequestException(LlmErrorKind.Timeout, "timeout"), _loc.IsChinese);
            HasEditorTestResult = true;
        }
        catch (Exception ex)
        {
            EditorTestSucceeded = false;
            EditorTestMessage = LlmErrors.Describe(LlmErrors.Wrap(ex, draft.ApiKey), _loc.IsChinese);
            HasEditorTestResult = true;
        }
        finally
        {
            IsTestingProvider = false;
        }
    }

    private LlmProviderConfig BuildDraft() => new()
    {
        Id = !IsAddingNew && SelectedProviderCard is not null ? SelectedProviderCard.Id : Guid.NewGuid().ToString("N"),
        Name = EditorName.Trim(),
        BaseUrl = EditorBaseUrl.Trim(),
        ApiKey = EditorApiKey.Trim(),
        Model = EditorModel.Trim(),
    };

    private bool ValidateDraft(LlmProviderConfig draft)
    {
        var error = LlmEndpoint.Validate(draft);
        if (error == LlmValidationError.None)
        {
            try
            {
                draft.BaseUrl = LlmEndpoint.NormalizeBaseUrl(draft.BaseUrl);
            }
            catch (ArgumentException)
            {
                error = LlmValidationError.BaseUrlInvalid;
            }
        }

        if (error != LlmValidationError.None)
        {
            return SetEditorError(error switch
            {
                LlmValidationError.NameRequired => "ValidationNameRequired",
                LlmValidationError.BaseUrlInvalid => "ValidationBaseUrlInvalid",
                LlmValidationError.ApiKeyRequired => "ValidationApiKeyRequired",
                _ => "ValidationModelRequired",
            });
        }

        draft.Temperature = null;
        var temperatureRaw = EditorTemperature.Trim();
        if (temperatureRaw.Length > 0)
        {
            if (!double.TryParse(temperatureRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var temperature) ||
                double.IsNaN(temperature) || temperature < 0 || temperature > 2)
            {
                return SetEditorError("ValidationTemperatureInvalid");
            }
            draft.Temperature = temperature;
        }

        draft.ContextLength = null;
        var contextRaw = EditorContextLength.Trim();
        if (contextRaw.Length > 0)
        {
            if (!int.TryParse(contextRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var contextLength) ||
                contextLength < 256 || contextLength > 2_000_000)
            {
                return SetEditorError("ValidationContextLengthInvalid");
            }
            draft.ContextLength = contextLength;
        }

        return true;
    }

    private bool SetEditorError(string key)
    {
        EditorError = _loc.Get(key);
        HasEditorError = true;
        return false;
    }

    // ---------------------------------------------------------------------
    // Network proxy
    // ---------------------------------------------------------------------

    [ObservableProperty]
    public partial bool ProxyEnabledInput { get; set; }

    [ObservableProperty]
    public partial string ProxyUrlInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProxyPriorityInput { get; set; } = ProxyPriorities.PreferProxy;

    [ObservableProperty]
    public partial bool ProxyBypassLocal { get; set; }

    [ObservableProperty]
    public partial bool HasSavedProxy { get; set; }

    [ObservableProperty]
    public partial string ProxyStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ProxyStatusIsError { get; set; }

    [ObservableProperty]
    public partial bool HasProxyStatus { get; set; }

    public bool ProxyConfigured => HasSavedProxy;
    public bool ProxyNotConfigured => !HasSavedProxy;

    public bool IsProxyPriorityAlways => ProxyPriorities.Normalize(ProxyPriorityInput) == ProxyPriorities.Always;
    public bool IsProxyPriorityPreferProxy => ProxyPriorities.Normalize(ProxyPriorityInput) == ProxyPriorities.PreferProxy;
    public bool IsProxyPriorityPreferDirect => ProxyPriorities.Normalize(ProxyPriorityInput) == ProxyPriorities.PreferDirect;

    public string ProxyCurrentStatusText
    {
        get
        {
            var settings = _services.Settings;
            if (!settings.ProxyEnabled)
                return _loc.Get("ProxyDisabledStatus");
            if (string.IsNullOrWhiteSpace(settings.ProxyUrl))
                return _loc.Get("ProxyEnabledNoUrlStatus");
            return _loc.Format(
                "ProxyEnabledStatusFormat",
                settings.ProxyUrl,
                ProxyPriorityLabel(settings.ProxyPriority));
        }
    }

    private static bool IsProxyActive(SettingsModel settings)
        => settings.ProxyEnabled && !string.IsNullOrWhiteSpace(settings.ProxyUrl);

    private string ProxyPriorityLabel(string priority) => ProxyPriorities.Normalize(priority) switch
    {
        ProxyPriorities.Always => _loc.Get("ProxyPriorityAlways"),
        ProxyPriorities.PreferDirect => _loc.Get("ProxyPriorityPreferDirect"),
        _ => _loc.Get("ProxyPriorityPreferProxy"),
    };

    partial void OnHasSavedProxyChanged(bool value)
    {
        OnPropertyChanged(nameof(ProxyCurrentStatusText));
        OnPropertyChanged(nameof(ProxyConfigured));
        OnPropertyChanged(nameof(ProxyNotConfigured));
    }

    partial void OnProxyPriorityInputChanged(string value)
    {
        OnPropertyChanged(nameof(IsProxyPriorityAlways));
        OnPropertyChanged(nameof(IsProxyPriorityPreferProxy));
        OnPropertyChanged(nameof(IsProxyPriorityPreferDirect));
    }

    partial void OnProxyUrlInputChanged(string value)
    {
        if (HasProxyStatus)
        {
            ProxyStatusMessage = string.Empty;
            HasProxyStatus = false;
        }
    }

    partial void OnProxyEnabledInputChanged(bool value)
    {
        if (HasProxyStatus)
        {
            ProxyStatusMessage = string.Empty;
            HasProxyStatus = false;
        }
    }

    partial void OnProxyBypassLocalChanged(bool value)
    {
        if (_initializingSettings)
            return;
        if (string.IsNullOrWhiteSpace(_services.Settings.ProxyUrl))
            return;
        UpdateSettingsSafely(s => s.ProxyBypassLocal = value);
    }

    [RelayCommand]
    private void SelectProxyPriority(string priority)
        => ProxyPriorityInput = ProxyPriorities.Normalize(priority);

    private void RefreshProxyState()
    {
        _initializingSettings = true;
        ProxyEnabledInput = _services.Settings.ProxyEnabled;
        ProxyUrlInput = _services.Settings.ProxyUrl;
        ProxyPriorityInput = ProxyPriorities.Normalize(_services.Settings.ProxyPriority);
        ProxyBypassLocal = _services.Settings.ProxyBypassLocal;
        _initializingSettings = false;
        HasSavedProxy = IsProxyActive(_services.Settings);
        OnPropertyChanged(nameof(ProxyCurrentStatusText));
        OnPropertyChanged(nameof(ProxyConfigured));
        OnPropertyChanged(nameof(ProxyNotConfigured));
        OnPropertyChanged(nameof(IsProxyPriorityAlways));
        OnPropertyChanged(nameof(IsProxyPriorityPreferProxy));
        OnPropertyChanged(nameof(IsProxyPriorityPreferDirect));
    }

    [RelayCommand]
    private void SaveProxySettings()
    {
        var raw = ProxyUrlInput.Trim();
        var normalized = string.Empty;
        if (raw.Length > 0 && !ProxySettingsValidator.TryNormalize(raw, out normalized, out _))
        {
            ProxyStatusMessage = _loc.Get("ProxyUrlInvalid");
            ProxyStatusIsError = true;
            HasProxyStatus = true;
            return;
        }
        if (ProxyEnabledInput && normalized.Length == 0)
        {
            ProxyStatusMessage = _loc.Get("ProxyUrlRequiredWhenEnabled");
            ProxyStatusIsError = true;
            HasProxyStatus = true;
            return;
        }

        var priority = ProxyPriorities.Normalize(ProxyPriorityInput);
        try
        {
            _services.UpdateSettings(s =>
            {
                s.ProxyEnabled = ProxyEnabledInput;
                s.ProxyUrl = normalized;
                s.ProxyPriority = priority;
                s.ProxyBypassLocal = ProxyBypassLocal;
            });
        }
        catch (Exception ex)
        {
            ProxyStatusMessage = _loc.Format("ToastSettingsSaveFailed", ex.Message);
            ProxyStatusIsError = true;
            HasProxyStatus = true;
            return;
        }

        ProxyUrlInput = normalized;
        ProxyPriorityInput = priority;
        HasSavedProxy = ProxyEnabledInput && normalized.Length > 0;
        ProxyStatusMessage = _loc.Get(ProxyEnabledInput ? "ProxySaved" : "ProxyCleared");
        ProxyStatusIsError = false;
        HasProxyStatus = true;
    }

    [RelayCommand]
    private void ClearProxySettings()
    {
        ProxyUrlInput = string.Empty;
        ProxyEnabledInput = false;
        try
        {
            _services.UpdateSettings(s =>
            {
                s.ProxyEnabled = false;
                s.ProxyUrl = string.Empty;
            });
        }
        catch (Exception ex)
        {
            ProxyStatusMessage = _loc.Format("ToastSettingsSaveFailed", ex.Message);
            ProxyStatusIsError = true;
            HasProxyStatus = true;
            return;
        }

        HasSavedProxy = false;
        ProxyStatusMessage = _loc.Get("ProxyCleared");
        ProxyStatusIsError = false;
        HasProxyStatus = true;
    }

    // ---------------------------------------------------------------------
    // GitHub
    // ---------------------------------------------------------------------

    [ObservableProperty]
    public partial string GitHubTokenInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasSavedGitHubToken { get; set; }

    [ObservableProperty]
    public partial bool IsTestingGitHub { get; set; }

    [ObservableProperty]
    public partial string GitHubStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool GitHubStatusIsError { get; set; }

    [ObservableProperty]
    public partial bool HasGitHubStatus { get; set; }

    public string GitHubTokenStatusText => HasSavedGitHubToken ? _loc.Get("GitHubTokenConfigured") : _loc.Get("GitHubNoToken");
    public bool GitHubTokenIsConfigured => HasSavedGitHubToken;
    public bool GitHubTokenIsNotConfigured => !HasSavedGitHubToken;
    public string GitHubTestButtonText => _loc.Get(IsTestingGitHub ? "GitHubTesting" : "GitHubTest");

    partial void OnHasSavedGitHubTokenChanged(bool value)
    {
        OnPropertyChanged(nameof(GitHubTokenStatusText));
        OnPropertyChanged(nameof(GitHubTokenIsConfigured));
        OnPropertyChanged(nameof(GitHubTokenIsNotConfigured));
    }

    partial void OnIsTestingGitHubChanged(bool value) => OnPropertyChanged(nameof(GitHubTestButtonText));

    private void RefreshGitHubState()
    {
        HasSavedGitHubToken = !string.IsNullOrWhiteSpace(_services.Settings.GitHubToken);
    }

    [RelayCommand]
    private void SaveGitHubToken()
    {
        var token = GitHubTokenInput.Trim();
        try
        {
            _services.UpdateSettings(s => s.GitHubToken = token);
        }
        catch (Exception ex)
        {
            GitHubStatusMessage = _loc.Format("ToastSettingsSaveFailed", ex.Message);
            GitHubStatusIsError = true;
            HasGitHubStatus = true;
            return;
        }

        GitHubTokenInput = token;
        HasSavedGitHubToken = token.Length > 0;
        GitHubStatusMessage = _loc.Get(token.Length > 0 ? "GitHubSaved" : "GitHubCleared");
        GitHubStatusIsError = false;
        HasGitHubStatus = true;
    }

    [RelayCommand]
    private void ClearGitHubToken()
    {
        GitHubTokenInput = string.Empty;
        try
        {
            _services.UpdateSettings(s => s.GitHubToken = string.Empty);
        }
        catch (Exception ex)
        {
            GitHubStatusMessage = _loc.Format("ToastSettingsSaveFailed", ex.Message);
            GitHubStatusIsError = true;
            HasGitHubStatus = true;
            return;
        }

        HasSavedGitHubToken = false;
        GitHubStatusMessage = _loc.Get("GitHubCleared");
        GitHubStatusIsError = false;
        HasGitHubStatus = true;
    }

    [RelayCommand]
    private async Task TestGitHubTokenAsync()
    {
        var token = GitHubTokenInput.Trim();
        if (token.Length == 0)
            token = _services.Settings.GitHubToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            GitHubStatusMessage = _loc.Get("GitHubNoToken");
            GitHubStatusIsError = true;
            HasGitHubStatus = true;
            return;
        }

        IsTestingGitHub = true;
        HasGitHubStatus = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var account = await _services.GitHub.TestTokenAsync(token, timeout.Token);
            // A successfully verified token should be the one used by analysis; persist it so a
            // test without clicking Save never leaves an old/empty token in effect.
            if (!string.Equals(token, _services.Settings.GitHubToken, StringComparison.Ordinal))
            {
                try
                {
                    _services.UpdateSettings(s => s.GitHubToken = token);
                    GitHubTokenInput = token;
                    HasSavedGitHubToken = true;
                }
                catch (Exception)
                {
                    // Keep showing the verification result; the user can still retry Save explicitly.
                }
            }
            var login = string.IsNullOrWhiteSpace(account.Name) ? account.Login : $"{account.Name} (@{account.Login})";
            var rate = account.RateLimitRemaining is int remaining && account.RateLimitLimit is int limit
                ? _loc.Format("GitHubRateSuffix", remaining, limit)
                : string.Empty;
            GitHubStatusMessage = _loc.Format("GitHubTestSuccess", login, rate);
            GitHubStatusIsError = false;
            HasGitHubStatus = true;
        }
        catch (OperationCanceledException)
        {
            GitHubStatusMessage = _loc.Format("GitHubTestFailed", GitHubErrors.Describe(new TimeoutException(), _loc.IsChinese));
            GitHubStatusIsError = true;
            HasGitHubStatus = true;
        }
        catch (Exception ex)
        {
            GitHubStatusMessage = _loc.Format("GitHubTestFailed", GitHubErrors.Describe(ex, _loc.IsChinese));
            GitHubStatusIsError = true;
            HasGitHubStatus = true;
        }
        finally
        {
            IsTestingGitHub = false;
        }
    }

    // ---------------------------------------------------------------------
    // About
    // ---------------------------------------------------------------------

    public string VersionText
    {
        get
        {
            var version = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
                ?? "1.0";
            var plus = version.IndexOf('+');
            return plus >= 0 ? version[..plus] : version;
        }
    }

    // ---------------------------------------------------------------------
    // Configuration pack export / import (master-lock encrypted)
    // ---------------------------------------------------------------------

    [ObservableProperty]
    public partial string ConfigStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ConfigStatusIsError { get; set; }

    public bool HasConfigStatus => !string.IsNullOrWhiteSpace(ConfigStatusMessage);

    partial void OnConfigStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasConfigStatus));

    [RelayCommand]
    private async Task ExportConfigAsync()
    {
        if (PickConfigExportPath is null || RequestConfigMasterPassword is null)
            return;

        var masterPassword = await RequestConfigMasterPassword(true, null);
        if (string.IsNullOrEmpty(masterPassword))
            return;
        var path = await PickConfigExportPath($"Kumoa-config-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            var json = _services.ExportConfig(masterPassword);
            await File.WriteAllTextAsync(path, json);
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    // Best effort only; the file is already encrypted.
                }
            }
            ConfigStatusMessage = _loc.Format(
                "ConfigExportSuccessFormat",
                Path.GetFileName(path),
                _loc.Get("ConfigEncryptedMarker"));
            ConfigStatusIsError = false;
        }
        catch (Exception ex)
        {
            ConfigStatusMessage = _loc.Format("ConfigOperationFailedFormat", ex.Message);
            ConfigStatusIsError = true;
        }
    }

    [RelayCommand]
    private async Task ImportConfigAsync()
    {
        if (PickConfigImportPath is null)
            return;
        var path = await PickConfigImportPath();
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            var raw = await File.ReadAllTextAsync(path);
            ConfigBundle bundle;
            if (ConfigBundleService.IsEncrypted(raw))
            {
                if (RequestConfigMasterPassword is null)
                {
                    ConfigStatusMessage = _loc.Get("ConfigPasswordRequired");
                    ConfigStatusIsError = true;
                    return;
                }
                ConfigBundle? unlocked = null;
                string? promptError = null;
                for (var attempt = 0; unlocked is null; attempt++)
                {
                    var masterPassword = await RequestConfigMasterPassword(false, promptError);
                    if (masterPassword is null)
                        return;
                    try
                    {
                        unlocked = ConfigBundleService.Parse(raw, masterPassword);
                    }
                    catch (ConfigBundleWrongPasswordException)
                    {
                        promptError = _loc.Get("ConfigWrongPassword");
                        if (attempt >= 2)
                        {
                            ConfigStatusMessage = promptError;
                            ConfigStatusIsError = true;
                            return;
                        }
                    }
                }
                bundle = unlocked;
            }
            else
            {
                bundle = ConfigBundleService.Parse(raw);
            }

            var providerCount = bundle.Providers?.Providers?.Count ?? 0;
            if (ConfirmConfigImportAsync is not null)
            {
                var secretsNote = _loc.Get(bundle.IncludesSecrets ? "ConfigImportHasSecrets" : "ConfigImportNoSecrets");
                if (!await ConfirmConfigImportAsync(
                        _loc.Get("ConfigImportConfirmTitle"),
                        _loc.Format("ConfigImportConfirmMessageFormat", providerCount, secretsNote)))
                {
                    return;
                }
            }

            var result = _services.ImportConfig(bundle);
            RefreshFromSettingsAfterImport();
            ConfigStatusMessage = result.PreservedSecrets > 0
                ? _loc.Format("ConfigImportSuccessPreservedFormat", result.ProviderCount, result.PreservedSecrets)
                : _loc.Format("ConfigImportSuccessFormat", result.ProviderCount);
            ConfigStatusIsError = false;
        }
        catch (ConfigBundleWrongPasswordException)
        {
            ConfigStatusMessage = _loc.Get("ConfigWrongPassword");
            ConfigStatusIsError = true;
        }
        catch (ConfigBundlePasswordRequiredException)
        {
            ConfigStatusMessage = _loc.Get("ConfigPasswordRequired");
            ConfigStatusIsError = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ConfigStatusMessage = _loc.Format("ConfigOperationFailedFormat", ex.Message);
            ConfigStatusIsError = true;
        }
        catch (Exception ex)
        {
            ConfigStatusMessage = _loc.Format("ConfigOperationFailedFormat", ex.Message);
            ConfigStatusIsError = true;
        }
    }

    private void RefreshFromSettingsAfterImport()
    {
        _initializingSettings = true;
        AutoAnalyze = _services.Settings.AutoAnalyzeAfterImport;
        FocusImportedLink = _services.Settings.FocusImportedLink;
        FetchPageMetadata = _services.Settings.FetchPageMetadata;
        BrowserRenderFallback = _services.Settings.BrowserRenderFallback;
        GitHubTokenInput = _services.Settings.GitHubToken;
        HasSavedGitHubToken = !string.IsNullOrWhiteSpace(_services.Settings.GitHubToken);
        ProxyEnabledInput = _services.Settings.ProxyEnabled;
        ProxyUrlInput = _services.Settings.ProxyUrl;
        ProxyPriorityInput = ProxyPriorities.Normalize(_services.Settings.ProxyPriority);
        ProxyBypassLocal = _services.Settings.ProxyBypassLocal;
        HasSavedProxy = IsProxyActive(_services.Settings);
        CustomCategoriesText = string.Join(Environment.NewLine, _services.Settings.AnalysisCategories);
        CustomPromptText = _services.Settings.CustomAnalysisPrompt;
        AnalysisConcurrencyInput = _services.Settings.AnalysisConcurrency.ToString(CultureInfo.InvariantCulture);
        GitHubConcurrencyInput = _services.Settings.GitHubConcurrency.ToString(CultureInfo.InvariantCulture);
        _initializingSettings = false;

        OnPropertyChanged(nameof(IsChinese));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(ProxyCurrentStatusText));
        OnPropertyChanged(nameof(ProxyConfigured));
        OnPropertyChanged(nameof(ProxyNotConfigured));
        OnPropertyChanged(nameof(IsProxyPriorityAlways));
        OnPropertyChanged(nameof(IsProxyPriorityPreferProxy));
        OnPropertyChanged(nameof(IsProxyPriorityPreferDirect));
        OnPropertyChanged(nameof(GitHubTokenStatusText));
        OnPropertyChanged(nameof(GitHubTokenIsConfigured));
        OnPropertyChanged(nameof(GitHubTokenIsNotConfigured));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageSubtitle));
        OnPropertyChanged(nameof(PageTip));

        IsAddingNew = false;
        RefreshProviderCards(_services.ActiveProvider?.Id);
        LoadEditor(SelectedProviderCard);
        ClearEditorFeedback();
        RaiseEditorState();
    }

    // ---------------------------------------------------------------------
    // External changes
    // ---------------------------------------------------------------------

    private void OnExternalSettingsChanged(object? sender, EventArgs e)
    {
        if (UseNativeTitleBar != _services.Settings.UseNativeTitleBar)
        {
            _initializingSettings = true;
            try
            {
                UseNativeTitleBar = _services.Settings.UseNativeTitleBar;
            }
            finally
            {
                _initializingSettings = false;
            }
        }
        RefreshGitHubState();
        RefreshProxyState();
        OnPropertyChanged(nameof(IsChinese));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageSubtitle));
        OnPropertyChanged(nameof(PageTip));
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(CanSetActiveProvider));
        OnPropertyChanged(nameof(ShowActiveBadge));
        OnPropertyChanged(nameof(GitHubTestButtonText));
    }
}
