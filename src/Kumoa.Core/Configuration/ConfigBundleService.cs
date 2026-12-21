using System.Text.Json;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;

namespace Kumoa.Core.Configuration;

/// <summary>Portable configuration pack containing settings and model providers.</summary>
public sealed class ConfigBundle
{
    public int FormatVersion { get; set; } = 1;
    public DateTimeOffset ExportedAtUtc { get; set; }
    public string AppVersion { get; set; } = string.Empty;
    public bool IncludesSecrets { get; set; }
    public SettingsModel Settings { get; set; } = new();
    public ProviderStore Providers { get; set; } = new();
}

/// <summary>Outcome of merging an imported configuration bundle with the current local state.</summary>
public sealed record ConfigImportResult(
    SettingsModel Settings,
    ProviderStore Providers,
    bool IncludesSecrets,
    int ProviderCount,
    int PreservedSecrets);

/// <summary>
/// Exports and imports a portable configuration pack. API keys, the GitHub token and proxy
/// credentials can optionally be included; otherwise local secrets are stripped on export and
/// preserved on import when a matching local provider/token exists.
/// </summary>
public static class ConfigBundleService
{
    public const int CurrentFormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static string Export(
        SettingsModel settings,
        ProviderStore providers,
        bool includeSecrets,
        string appVersion,
        DateTimeOffset? exportedAtUtc = null)
    {
        var storedSettings = CloneSettings(settings);
        storedSettings.GitHubToken = includeSecrets ? settings.GitHubToken ?? string.Empty : string.Empty;
        storedSettings.ProxyUrl = includeSecrets ? settings.ProxyUrl ?? string.Empty : StripProxyCredentials(settings.ProxyUrl);

        var storedProviders = new ProviderStore
        {
            Providers = (providers.Providers ?? []).Select(provider =>
            {
                var copy = provider.Clone();
                copy.ApiKey = includeSecrets ? provider.ApiKey ?? string.Empty : string.Empty;
                return copy;
            }).ToList(),
        };

        var bundle = new ConfigBundle
        {
            FormatVersion = CurrentFormatVersion,
            ExportedAtUtc = exportedAtUtc ?? DateTimeOffset.UtcNow,
            AppVersion = appVersion ?? string.Empty,
            IncludesSecrets = includeSecrets,
            Settings = storedSettings,
            Providers = storedProviders,
        };
        return JsonSerializer.Serialize(bundle, JsonOptions);
    }

    public static ConfigBundle Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("The configuration file is empty.");
        ConfigBundle? bundle;
        try
        {
            bundle = JsonSerializer.Deserialize<ConfigBundle>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The configuration file is not valid JSON.", ex);
        }

        if (bundle is null)
            throw new InvalidDataException("The configuration file is empty.");
        if (bundle.FormatVersion <= 0 || bundle.FormatVersion > CurrentFormatVersion)
            throw new InvalidDataException($"Unsupported configuration format version: {bundle.FormatVersion}.");
        bundle.Settings ??= new SettingsModel();
        // Older bundles enabled the proxy implicitly whenever ProxyUrl was non-empty.
        if (!HasSettingsProperty(json, "proxyEnabled") &&
            !string.IsNullOrWhiteSpace(bundle.Settings.ProxyUrl))
        {
            bundle.Settings.ProxyEnabled = true;
        }
        bundle.Settings.ProxyPriority = ProxyPriorities.Normalize(bundle.Settings.ProxyPriority);
        bundle.Providers ??= new ProviderStore();
        bundle.Providers.Providers ??= [];
        return bundle;
    }

    public static ConfigImportResult Merge(ConfigBundle bundle, SettingsModel currentSettings, ProviderStore currentProviders)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var settings = CloneSettings(bundle.Settings ?? new SettingsModel());
        var providers = (bundle.Providers?.Providers ?? [])
            .Where(p => p is not null)
            .Select(p => p.Clone())
            .ToList();

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            provider.Id = string.IsNullOrWhiteSpace(provider.Id) || !seenIds.Add(provider.Id)
                ? Guid.NewGuid().ToString("N")
                : provider.Id;
            seenIds.Add(provider.Id);
            provider.Name ??= string.Empty;
            provider.BaseUrl ??= string.Empty;
            provider.ApiKey ??= string.Empty;
            provider.Model ??= string.Empty;
            if (provider.Temperature is < 0 or > 2 || double.IsNaN(provider.Temperature ?? 0))
                provider.Temperature = null;
            if (provider.ContextLength is < 256 or > 2_000_000)
                provider.ContextLength = null;
            if (provider.Concurrency is < 1 or > 8)
                provider.Concurrency = null;
        }

        settings.GitHubToken ??= string.Empty;
        if (settings.AnalysisConcurrency is < 1 or > 8)
            settings.AnalysisConcurrency = 3;
        if (settings.GitHubConcurrency is < 1 or > 8)
            settings.GitHubConcurrency = 1;
        settings.ProxyUrl ??= string.Empty;
        settings.ProxyPriority = ProxyPriorities.Normalize(settings.ProxyPriority);
        settings.CustomAnalysisPrompt ??= string.Empty;
        settings.AnalysisCategories = (settings.AnalysisCategories ?? [])
            .Select(c => (c ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();

        var preserved = 0;
        if (!bundle.IncludesSecrets)
        {
            if (string.IsNullOrEmpty(settings.GitHubToken) &&
                !string.IsNullOrEmpty(currentSettings.GitHubToken))
            {
                settings.GitHubToken = currentSettings.GitHubToken;
                preserved++;
            }

            foreach (var provider in providers.Where(p => string.IsNullOrEmpty(p.ApiKey)))
            {
                var match = currentProviders.Providers.FirstOrDefault(p => string.Equals(p.Id, provider.Id, StringComparison.Ordinal))
                            ?? currentProviders.Providers.FirstOrDefault(p =>
                                string.Equals((p.BaseUrl ?? string.Empty).Trim().TrimEnd('/'), (provider.BaseUrl ?? string.Empty).Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase) &&
                                string.Equals((p.Model ?? string.Empty).Trim(), (provider.Model ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                            ?? currentProviders.Providers.FirstOrDefault(p =>
                                string.Equals(p.Name, provider.Name, StringComparison.OrdinalIgnoreCase));
                if (match is null || string.IsNullOrEmpty(match.ApiKey))
                    continue;
                provider.ApiKey = match.ApiKey;
                preserved++;
            }
        }

        settings.ActiveProviderId = string.IsNullOrWhiteSpace(settings.ActiveProviderId) ||
                                    providers.All(p => !string.Equals(p.Id, settings.ActiveProviderId, StringComparison.Ordinal))
            ? providers.FirstOrDefault()?.Id ?? string.Empty
            : settings.ActiveProviderId;

        return new ConfigImportResult(
            settings,
            new ProviderStore { Providers = providers },
            bundle.IncludesSecrets,
            providers.Count,
            preserved);
    }

    /// <summary>Removes <c>user:password@</c> credentials from a proxy URL for secret-free exports.</summary>
    public static string StripProxyCredentials(string? proxyUrl)
    {
        if (string.IsNullOrWhiteSpace(proxyUrl))
            return string.Empty;
        var schemeEnd = proxyUrl.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
            return proxyUrl;
        var rest = proxyUrl[(schemeEnd + 3)..];
        var at = rest.LastIndexOf('@');
        return at < 0 ? proxyUrl : proxyUrl[..(schemeEnd + 3)] + rest[(at + 1)..];
    }

    private static bool HasSettingsProperty(string json, string propertyName)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, "settings", StringComparison.OrdinalIgnoreCase) ||
                    property.Value.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var nested in property.Value.EnumerateObject())
                {
                    if (string.Equals(nested.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch (JsonException)
        {
            // Invalid JSON is reported by the caller through normal parsing.
        }
        return false;
    }

    private static SettingsModel CloneSettings(SettingsModel source) => new()
    {
        Language = source.Language,
        Theme = source.Theme,
        ActiveProviderId = source.ActiveProviderId,
        FetchPageMetadata = source.FetchPageMetadata,
        BrowserRenderFallback = source.BrowserRenderFallback,
        AutoAnalyzeAfterImport = source.AutoAnalyzeAfterImport,
        FocusImportedLink = source.FocusImportedLink,
        UseNativeTitleBar = source.UseNativeTitleBar,
        GitHubToken = source.GitHubToken,
        AnalysisConcurrency = source.AnalysisConcurrency is >= 1 and <= 8 ? source.AnalysisConcurrency : 3,
        GitHubConcurrency = source.GitHubConcurrency is >= 1 and <= 8 ? source.GitHubConcurrency : 1,
        ProxyEnabled = source.ProxyEnabled,
        ProxyUrl = source.ProxyUrl,
        ProxyPriority = ProxyPriorities.Normalize(source.ProxyPriority),
        ProxyBypassLocal = source.ProxyBypassLocal,
        CustomAnalysisPrompt = source.CustomAnalysisPrompt,
        AnalysisCategories = [.. source.AnalysisCategories ?? []],
    };
}
