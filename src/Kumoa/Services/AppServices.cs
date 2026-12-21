using Avalonia;
using Avalonia.Styling;
using Kumoa.Core.Configuration;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Services;

/// <summary>Composition root shared by the main window and dialogs.</summary>
public sealed class AppServices
{
    private readonly Application _application;

    public AppServices(Application application, HttpClient? httpClient = null)
    {
        _application = application;
        Paths = new AppPaths();
        Store = new SettingsStore(Paths);
        Settings = Store.LoadSettings();
        Providers = Store.LoadProviders();
        Localization = new LocalizationService(application);

        Repository = new LinkRepository(Paths.DatabasePath);
        Backup = new BackupService(
            Repository,
            Paths.SnapshotsDirectory,
            typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "1.0");
        LibrarySync = new LibrarySyncService(
            Paths,
            Repository,
            Backup,
            typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "1.0");
        Analyzer = new MafLinkAnalyzer();
        _customHttpClient = httpClient;
        RebuildNetworkServices();
    }

    private readonly HttpClient? _customHttpClient;

    public AppPaths Paths { get; }
    public SettingsStore Store { get; }
    public SettingsModel Settings { get; }
    public ProviderStore Providers { get; }
    public LocalizationService Localization { get; }
    public LinkRepository Repository { get; }
    public BackupService Backup { get; }
    public LibrarySyncService LibrarySync { get; }
    public GitHubService GitHub { get; private set; } = null!;
    public PageMetadataService Pages { get; private set; } = null!;
    public LinkCheckerService LinkChecker { get; private set; } = null!;
    public MafLinkAnalyzer Analyzer { get; }
    public LinkAnalysisService Analysis { get; private set; } = null!;
    public LinkSyncService Sync { get; private set; } = null!;

    public ProxyOptions NetworkProxy => ProxyOptions.FromSettings(Settings);

    private void RebuildNetworkServices()
    {
        // A fresh handler is created whenever proxy settings change; in-flight requests keep
        // their previous client alive until they finish.
        var http = _customHttpClient ?? ProxyHttpClientFactory.CreateHttpClient(NetworkProxy, TimeSpan.FromSeconds(90));
        // Handle GitHub redirects manually: automatic redirect handling drops the Authorization
        // header, which caused renamed repositories to fall back to the 60/hour anonymous limit.
        var gitHubHttp = _customHttpClient ?? ProxyHttpClientFactory.CreateHttpClient(
            NetworkProxy, TimeSpan.FromSeconds(90), allowAutoRedirect: false);
        GitHub = new GitHubService(gitHubHttp);
        GitHub.SetConcurrency(Settings.GitHubConcurrency);
        GitHub.SetRequestSpacing(TimeSpan.FromMilliseconds(300));
        Pages = new PageMetadataService(http, new CdpBrowserRenderer(NetworkProxy));
        LinkChecker = new LinkCheckerService(http);
        Analysis = new LinkAnalysisService(Repository, GitHub, Pages, Analyzer);
        Analysis.SetAiConcurrency(Settings.AnalysisConcurrency);
        Sync = new LinkSyncService(Repository, GitHub);
    }

    public event EventHandler? SettingsChanged;
    public event EventHandler? ProvidersChanged;

    public LlmProviderConfig? ActiveProvider
    {
        get
        {
            if (Providers.Providers.Count == 0)
                return null;
            return Providers.Providers.FirstOrDefault(p => p.Id == Settings.ActiveProviderId) ?? Providers.Providers[0];
        }
    }

    public void Initialize()
    {
        Repository.InitializeAsync().GetAwaiter().GetResult();
        Localization.Initialize(Settings.Language);
        ApplyThemeVariant(Settings.Theme);
    }

    public void UpdateSettings(Action<SettingsModel> mutate)
    {
        var previousProxyUrl = Settings.ProxyUrl;
        var previousProxyEnabled = Settings.ProxyEnabled;
        var previousProxyPriority = ProxyPriorities.Normalize(Settings.ProxyPriority);
        var previousBypassLocal = Settings.ProxyBypassLocal;
        var previousGitHubConcurrency = Settings.GitHubConcurrency;
        var previousAnalysisConcurrency = Settings.AnalysisConcurrency;
        mutate(Settings);
        Store.SaveSettings(Settings);
        if (!string.Equals(previousProxyUrl, Settings.ProxyUrl, StringComparison.Ordinal) ||
            previousProxyEnabled != Settings.ProxyEnabled ||
            previousProxyPriority != ProxyPriorities.Normalize(Settings.ProxyPriority) ||
            previousBypassLocal != Settings.ProxyBypassLocal)
        {
            RebuildNetworkServices();
        }
        else
        {
            if (previousGitHubConcurrency != Settings.GitHubConcurrency)
                GitHub.SetConcurrency(Settings.GitHubConcurrency);
            if (previousAnalysisConcurrency != Settings.AnalysisConcurrency)
                Analysis.SetAiConcurrency(Settings.AnalysisConcurrency);
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Persists local-only UI state (such as sidebar folder expansion) without raising SettingsChanged.</summary>
    public void SaveLocalSettings(Action<SettingsModel> mutate)
    {
        mutate(Settings);
        Store.SaveSettings(Settings);
    }

    public void SetLanguage(string language)
    {
        var normalized = language == LocalizationService.English ? LocalizationService.English : LocalizationService.Chinese;
        Localization.SetLanguage(normalized);
        UpdateSettings(s => s.Language = normalized);
    }

    public void SetTheme(string theme)
    {
        if (theme is not ("System" or "Light" or "Dark"))
            theme = "System";
        ApplyThemeVariant(theme);
        UpdateSettings(s => s.Theme = theme);
    }

    public void SaveProviders()
    {
        Store.SaveProviders(Providers);
        ProvidersChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyProvidersChanged() => ProvidersChanged?.Invoke(this, EventArgs.Empty);

    // ---------------------------------------------------------------------
    // Portable configuration pack (settings + providers)
    // ---------------------------------------------------------------------

    public string ExportConfig(string masterPassword)
        => ConfigBundleService.ExportEncrypted(
            Settings,
            Providers,
            masterPassword,
            typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "1.0");

    /// <summary>Parses and imports a configuration pack (encrypted files require the master password).</summary>
    public ConfigImportResult ImportConfig(string json, string? masterPassword = null)
    {
        var bundle = ConfigBundleService.Parse(json, masterPassword);
        return ImportConfig(bundle);
    }

    /// <summary>Imports a parsed configuration bundle, persists it and applies language, theme and network changes.</summary>
    public ConfigImportResult ImportConfig(ConfigBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var merged = ConfigBundleService.Merge(bundle, Settings, Providers);
        var incoming = merged.Settings;

        Settings.Language = incoming.Language is LocalizationService.Chinese or LocalizationService.English
            ? incoming.Language
            : AppPaths.DefaultLanguage();
        Settings.Theme = incoming.Theme is "System" or "Light" or "Dark" ? incoming.Theme : "System";
        Settings.FetchPageMetadata = incoming.FetchPageMetadata;
        Settings.BrowserRenderFallback = incoming.BrowserRenderFallback;
        Settings.AutoAnalyzeAfterImport = incoming.AutoAnalyzeAfterImport;
        Settings.FocusImportedLink = incoming.FocusImportedLink;
        Settings.UseNativeTitleBar = incoming.UseNativeTitleBar;
        Settings.LibrarySyncKind = LibrarySyncTargetKinds.Normalize(incoming.LibrarySyncKind);
        Settings.LibrarySyncPath = incoming.LibrarySyncPath ?? string.Empty;
        Settings.LibrarySyncSmbDomain = incoming.LibrarySyncSmbDomain ?? string.Empty;
        Settings.LibrarySyncSmbUsername = incoming.LibrarySyncSmbUsername ?? string.Empty;
        Settings.LibrarySyncSmbPassword = incoming.LibrarySyncSmbPassword ?? string.Empty;
        Settings.GitHubToken = incoming.GitHubToken ?? string.Empty;
        Settings.AnalysisConcurrency = incoming.AnalysisConcurrency is >= 1 and <= 8 ? incoming.AnalysisConcurrency : 3;
        Settings.GitHubConcurrency = incoming.GitHubConcurrency is >= 1 and <= 8 ? incoming.GitHubConcurrency : 1;
        Settings.ProxyEnabled = incoming.ProxyEnabled;
        Settings.ProxyUrl = incoming.ProxyUrl ?? string.Empty;
        Settings.ProxyPriority = ProxyPriorities.Normalize(incoming.ProxyPriority);
        Settings.ProxyBypassLocal = incoming.ProxyBypassLocal;
        Settings.CustomAnalysisPrompt = incoming.CustomAnalysisPrompt ?? string.Empty;
        Settings.AnalysisCategories = [.. incoming.AnalysisCategories ?? []];
        Settings.ActiveProviderId = incoming.ActiveProviderId ?? string.Empty;

        Providers.Providers.Clear();
        foreach (var provider in merged.Providers.Providers)
            Providers.Providers.Add(provider.Clone());
        if (Providers.Providers.Count == 0)
            Settings.ActiveProviderId = string.Empty;
        else if (Providers.Providers.All(p => !string.Equals(p.Id, Settings.ActiveProviderId, StringComparison.Ordinal)))
            Settings.ActiveProviderId = Providers.Providers[0].Id;

        Store.SaveSettings(Settings);
        Store.SaveProviders(Providers);

        Localization.SetLanguage(Settings.Language);
        ApplyThemeVariant(Settings.Theme);
        RebuildNetworkServices();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        ProvidersChanged?.Invoke(this, EventArgs.Empty);
        return merged;
    }

    private void ApplyThemeVariant(string theme)
    {
        _application.RequestedThemeVariant = theme switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }
}
