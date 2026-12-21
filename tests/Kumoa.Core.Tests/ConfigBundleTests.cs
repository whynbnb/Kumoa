using Kumoa.Core.Configuration;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;

namespace Kumoa.Core.Tests;

public class ConfigBundleTests
{
    private static SettingsModel Settings() => new()
    {
        Language = "en-US",
        Theme = "Dark",
        ActiveProviderId = "p1",
        GitHubToken = "ghp_secret",
        ProxyEnabled = true,
        ProxyUrl = "socks5://alice:p%40ss@proxy.example:1080",
        ProxyPriority = ProxyPriorities.PreferDirect,
        ProxyBypassLocal = false,
        CustomAnalysisPrompt = "focus on audience",
        AnalysisCategories = ["Tools", "Learning"],
        BrowserRenderFallback = false,
        FocusImportedLink = false,
        UseNativeTitleBar = true,
    };

    private static ProviderStore Providers() => new()
    {
        Providers =
        [
            new LlmProviderConfig
            {
                Id = "p1", Name = "Local", BaseUrl = "http://localhost:11434/v1", ApiKey = "sk-secret", Model = "qwen",
                Temperature = 0.4, ContextLength = 8192, Concurrency = 4,
            },
        ],
    };

    [Fact]
    public void ExportWithoutSecrets_StripsKeysTokenAndProxyCredentials_ButKeepsStructure()
    {
        var json = ConfigBundleService.Export(Settings(), Providers(), includeSecrets: false, "1.4.0");

        Assert.DoesNotContain("sk-secret", json);
        Assert.DoesNotContain("ghp_secret", json);
        Assert.DoesNotContain("p%40ss", json);
        Assert.DoesNotContain("alice", json);

        var bundle = ConfigBundleService.Parse(json);
        Assert.Equal(ConfigBundleService.CurrentFormatVersion, bundle.FormatVersion);
        Assert.Equal("1.4.0", bundle.AppVersion);
        Assert.False(bundle.IncludesSecrets);
        Assert.Equal("socks5://proxy.example:1080", bundle.Settings.ProxyUrl);
        Assert.True(bundle.Settings.ProxyEnabled);
        Assert.Equal(ProxyPriorities.PreferDirect, bundle.Settings.ProxyPriority);
        Assert.Equal(string.Empty, bundle.Settings.GitHubToken);
        Assert.Equal("focus on audience", bundle.Settings.CustomAnalysisPrompt);
        Assert.Equal(["Tools", "Learning"], bundle.Settings.AnalysisCategories);
        Assert.False(bundle.Settings.BrowserRenderFallback);
        Assert.False(bundle.Settings.FocusImportedLink);
        Assert.True(bundle.Settings.UseNativeTitleBar);
        var provider = Assert.Single(bundle.Providers.Providers);
        Assert.Equal(string.Empty, provider.ApiKey);
        Assert.Equal(0.4, provider.Temperature);
        Assert.Equal(8192, provider.ContextLength);
        Assert.Equal(4, provider.Concurrency);
    }

    [Fact]
    public void Export_ExcludesLocalSidebarExpansionState()
    {
        var settings = Settings();
        settings.CollapsedFolderIds = ["folder-local"];
        settings.CollapsedVirtualFolderIds = ["virtual-local"];
        settings.MainSubfoldersCollapsed = true;

        var json = ConfigBundleService.Export(settings, Providers(), includeSecrets: false, "1.4.0");
        var bundle = ConfigBundleService.Parse(json);

        Assert.DoesNotContain("folder-local", json);
        Assert.DoesNotContain("virtual-local", json);
        Assert.Empty(bundle.Settings.CollapsedFolderIds);
        Assert.Empty(bundle.Settings.CollapsedVirtualFolderIds);
        Assert.False(bundle.Settings.MainSubfoldersCollapsed);
    }

    [Fact]
    public void ExportWithSecrets_KeepsSecrets()
    {
        var json = ConfigBundleService.Export(Settings(), Providers(), includeSecrets: true, "1.4.0");
        var bundle = ConfigBundleService.Parse(json);

        Assert.True(bundle.IncludesSecrets);
        Assert.Equal("ghp_secret", bundle.Settings.GitHubToken);
        Assert.Equal("socks5://alice:p%40ss@proxy.example:1080", bundle.Settings.ProxyUrl);
        Assert.Equal("sk-secret", Assert.Single(bundle.Providers.Providers).ApiKey);
    }

    [Fact]
    public void MergeWithoutSecrets_PreservesMatchingLocalSecrets()
    {
        var json = ConfigBundleService.Export(Settings(), Providers(), includeSecrets: false, "1.4.0");
        var bundle = ConfigBundleService.Parse(json);
        var currentSettings = new SettingsModel { GitHubToken = "ghp_current", ProxyUrl = "http://current-proxy:8080" };
        var currentProviders = new ProviderStore
        {
            Providers =
            [
                // Same base URL + model (ignoring a trailing slash) but a different id still matches.
                new LlmProviderConfig { Id = "other", Name = "Local copy", BaseUrl = "http://localhost:11434/v1/", ApiKey = "sk-current", Model = "qwen" },
            ],
        };

        var result = ConfigBundleService.Merge(bundle, currentSettings, currentProviders);

        Assert.False(result.IncludesSecrets);
        Assert.Equal(1, result.ProviderCount);
        Assert.Equal("ghp_current", result.Settings.GitHubToken);
        Assert.Equal("sk-current", result.Providers.Providers[0].ApiKey);
        Assert.Equal(2, result.PreservedSecrets); // GitHub token + provider key

        // Exact id match preserves the key.
        var idMatch = new ProviderStore
        {
            Providers = [new LlmProviderConfig { Id = "p1", Name = "Renamed", BaseUrl = "https://elsewhere.example/v1", ApiKey = "sk-by-id", Model = "other" }],
        };
        var result2 = ConfigBundleService.Merge(bundle, currentSettings, idMatch);
        Assert.Equal("sk-by-id", result2.Providers.Providers[0].ApiKey);
        Assert.Equal(2, result2.PreservedSecrets); // GitHub token + provider key

        // Same base URL + model (ignoring trailing slash) preserves the key.
        var urlMatch = new ProviderStore
        {
            Providers = [new LlmProviderConfig { Id = "other", Name = "x", BaseUrl = "http://localhost:11434/v1", ApiKey = "sk-by-url", Model = "qwen" }],
        };
        var result3 = ConfigBundleService.Merge(bundle, new SettingsModel(), urlMatch);
        Assert.Equal("sk-by-url", result3.Providers.Providers[0].ApiKey);
        Assert.Equal(1, result3.PreservedSecrets);
    }

    [Fact]
    public void Merge_PrefersImportedSecrets_AndSanitizesInvalidValues()
    {
        var bundle = new ConfigBundle
        {
            IncludesSecrets = true,
            Settings = new SettingsModel { ActiveProviderId = "missing", AnalysisCategories = [" A ", "a", ""] },
            Providers = new ProviderStore
            {
                Providers =
                [
                    new LlmProviderConfig { Id = "", Name = "N", BaseUrl = "http://x/v1", ApiKey = "k1", Model = "m", Temperature = 5, ContextLength = 10, Concurrency = 99 },
                    new LlmProviderConfig { Id = "", Name = "M", BaseUrl = "http://y/v1", ApiKey = "k2", Model = "m", Temperature = 0.7, ContextLength = 4096, Concurrency = 2 },
                ],
            },
        };
        var current = new ProviderStore { Providers = [new LlmProviderConfig { Id = "local", ApiKey = "local-key" }] };

        var result = ConfigBundleService.Merge(bundle, new SettingsModel { GitHubToken = "ghp_current" }, current);

        Assert.Equal(2, result.ProviderCount);
        Assert.Equal("k1", result.Providers.Providers[0].ApiKey);
        Assert.NotEqual(result.Providers.Providers[0].Id, result.Providers.Providers[1].Id);
        Assert.Null(result.Providers.Providers[0].Temperature);
        Assert.Null(result.Providers.Providers[0].ContextLength);
        Assert.Null(result.Providers.Providers[0].Concurrency);
        Assert.Equal(0.7, result.Providers.Providers[1].Temperature);
        Assert.Equal(["A"], result.Settings.AnalysisCategories);
        Assert.Equal(result.Providers.Providers[0].Id, result.Settings.ActiveProviderId);
        Assert.Equal(string.Empty, result.Settings.GitHubToken); // includes secrets -> do not reuse current token
        Assert.Equal(0, result.PreservedSecrets);
    }

    [Fact]
    public void Parse_LegacyBundleWithoutProxyEnabled_EnablesProxyWhenUrlPresent()
    {
        const string json = """
        {
          "formatVersion": 1,
          "includesSecrets": false,
          "settings": {
            "proxyUrl": "http://127.0.0.1:7890"
          }
        }
        """;

        var bundle = ConfigBundleService.Parse(json);

        Assert.True(bundle.Settings.ProxyEnabled);
        Assert.Equal(ProxyPriorities.PreferProxy, bundle.Settings.ProxyPriority);
        Assert.True(bundle.Settings.FocusImportedLink);
    }

    [Fact]
    public void Parse_RejectsInvalidOrUnsupportedFiles()
    {
        Assert.Throws<InvalidDataException>(() => ConfigBundleService.Parse(""));
        Assert.Throws<InvalidDataException>(() => ConfigBundleService.Parse("{ broken"));
        Assert.Throws<InvalidDataException>(() => ConfigBundleService.Parse("""{"formatVersion":99}"""));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("http://127.0.0.1:7890", "http://127.0.0.1:7890")]
    [InlineData("http://alice:secret@proxy.example:8080", "http://proxy.example:8080")]
    [InlineData("socks5://user:p%40ss@127.0.0.1:1080", "socks5://127.0.0.1:1080")]
    public void StripProxyCredentials_RemovesUserInfoOnly(string input, string expected)
        => Assert.Equal(expected, ConfigBundleService.StripProxyCredentials(input));
}
