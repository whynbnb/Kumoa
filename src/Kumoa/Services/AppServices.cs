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
            typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "1.4.0");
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
    public GitHubService GitHub { get; private set; } = null!;
    public PageMetadataService Pages { get; private set; } = null!;
    public LinkCheckerService LinkChecker { get; private set; } = null!;
    public MafLinkAnalyzer Analyzer { get; }
    public LinkAnalysisService Analysis { get; private set; } = null!;

    public ProxyOptions NetworkProxy => ProxyOptions.FromSettings(Settings);

    private void RebuildNetworkServices()
    {
        // A fresh handler is created whenever proxy settings change; in-flight requests keep
        // their previous client alive until they finish.
        var http = _customHttpClient ?? ProxyHttpClientFactory.CreateHttpClient(NetworkProxy, TimeSpan.FromSeconds(90));
        GitHub = new GitHubService(http);
        Pages = new PageMetadataService(http);
        LinkChecker = new LinkCheckerService(http);
        Analysis = new LinkAnalysisService(Repository, GitHub, Pages, Analyzer);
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
        var previousBypassLocal = Settings.ProxyBypassLocal;
        mutate(Settings);
        Store.SaveSettings(Settings);
        if (!string.Equals(previousProxyUrl, Settings.ProxyUrl, StringComparison.Ordinal) ||
            previousBypassLocal != Settings.ProxyBypassLocal)
        {
            RebuildNetworkServices();
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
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
