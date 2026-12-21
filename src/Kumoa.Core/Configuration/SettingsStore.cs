using System.Text.Json;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;

namespace Kumoa.Core.Configuration;

/// <summary>Loads and atomically saves local JSON configuration files with restricted permissions.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly AppPaths _paths;
    private readonly SecretProtector _protector;

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
        _protector = new SecretProtector(paths.SecretKeyPath);
    }

    public AppPaths Paths => _paths;

    public SettingsModel LoadSettings()
    {
        var settings = ReadJson<SettingsModel>(_paths.SettingsPath, out var rawSettings) ?? new SettingsModel
        {
            Language = AppPaths.DefaultLanguage(),
        };
        // Older settings files enabled the proxy implicitly whenever ProxyUrl was non-empty.
        if (rawSettings is not null &&
            !HasJsonProperty(rawSettings, "proxyEnabled") &&
            !string.IsNullOrWhiteSpace(settings.ProxyUrl))
        {
            settings.ProxyEnabled = true;
        }

        if (settings.Language is not ("zh-CN" or "en-US"))
            settings.Language = AppPaths.DefaultLanguage();
        if (settings.Theme is not ("System" or "Light" or "Dark"))
            settings.Theme = "System";
        settings.ActiveProviderId ??= string.Empty;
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
        settings.CollapsedFolderIds = NormalizeIds(settings.CollapsedFolderIds);
        settings.CollapsedVirtualFolderIds = NormalizeIds(settings.CollapsedVirtualFolderIds);
        settings.LibrarySyncKind = LibrarySyncTargetKinds.Normalize(settings.LibrarySyncKind);
        settings.LibrarySyncPath ??= string.Empty;
        settings.LibrarySyncSmbDomain ??= string.Empty;
        settings.LibrarySyncSmbUsername ??= string.Empty;
        settings.LibrarySyncSmbPassword ??= string.Empty;

        // Secrets are stored encrypted; legacy plaintext values pass through unchanged.
        settings.GitHubToken = _protector.Unprotect(settings.GitHubToken);
        settings.ProxyUrl = _protector.Unprotect(settings.ProxyUrl);
        settings.LibrarySyncSmbPassword = _protector.Unprotect(settings.LibrarySyncSmbPassword);
        return settings;
    }

    public void SaveSettings(SettingsModel settings)
    {
        // Never mutate the in-memory model: only the serialized copy holds protected values.
        var stored = new SettingsModel
        {
            Language = settings.Language,
            Theme = settings.Theme,
            ActiveProviderId = settings.ActiveProviderId,
            FetchPageMetadata = settings.FetchPageMetadata,
            BrowserRenderFallback = settings.BrowserRenderFallback,
            AutoAnalyzeAfterImport = settings.AutoAnalyzeAfterImport,
            FocusImportedLink = settings.FocusImportedLink,
            UseNativeTitleBar = settings.UseNativeTitleBar,
            LibrarySyncKind = LibrarySyncTargetKinds.Normalize(settings.LibrarySyncKind),
            LibrarySyncPath = settings.LibrarySyncPath ?? string.Empty,
            LibrarySyncSmbDomain = settings.LibrarySyncSmbDomain ?? string.Empty,
            LibrarySyncSmbUsername = settings.LibrarySyncSmbUsername ?? string.Empty,
            LibrarySyncSmbPassword = _protector.Protect(settings.LibrarySyncSmbPassword ?? string.Empty),
            CollapsedFolderIds = NormalizeIds(settings.CollapsedFolderIds),
            CollapsedVirtualFolderIds = NormalizeIds(settings.CollapsedVirtualFolderIds),
            MainSubfoldersCollapsed = settings.MainSubfoldersCollapsed,
            GitHubToken = _protector.Protect(settings.GitHubToken),
            AnalysisConcurrency = settings.AnalysisConcurrency is >= 1 and <= 8 ? settings.AnalysisConcurrency : 3,
            GitHubConcurrency = settings.GitHubConcurrency is >= 1 and <= 8 ? settings.GitHubConcurrency : 1,
            ProxyEnabled = settings.ProxyEnabled,
            ProxyUrl = _protector.Protect(settings.ProxyUrl),
            ProxyPriority = ProxyPriorities.Normalize(settings.ProxyPriority),
            ProxyBypassLocal = settings.ProxyBypassLocal,
            CustomAnalysisPrompt = settings.CustomAnalysisPrompt,
            AnalysisCategories = [.. settings.AnalysisCategories],
        };
        WriteJson(_paths.SettingsPath, stored);
    }

    private static List<string> NormalizeIds(IEnumerable<string>? ids)
        => (ids ?? [])
            .Select(id => (id ?? string.Empty).Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(20_000)
            .ToList();

    public ProviderStore LoadProviders()
    {
        var store = ReadJson<ProviderStore>(_paths.ProvidersPath) ?? new ProviderStore();
        store.Providers ??= [];
        foreach (var provider in store.Providers)
        {
            provider.Id = string.IsNullOrWhiteSpace(provider.Id) ? Guid.NewGuid().ToString("N") : provider.Id;
            provider.Name ??= string.Empty;
            provider.BaseUrl ??= string.Empty;
            provider.ApiKey = _protector.Unprotect(provider.ApiKey ?? string.Empty);
            provider.Model ??= string.Empty;
        }

        return store;
    }

    public void SaveProviders(ProviderStore store)
    {
        var stored = new ProviderStore
        {
            Providers = store.Providers.Select(provider =>
            {
                var copy = provider.Clone();
                copy.ApiKey = _protector.Protect(provider.ApiKey);
                return copy;
            }).ToList(),
        };
        WriteJson(_paths.ProvidersPath, stored);
    }

    private static T? ReadJson<T>(string path) where T : class
        => ReadJson<T>(path, out _);

    private static T? ReadJson<T>(string path, out string? rawJson) where T : class
    {
        rawJson = null;
        try
        {
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path);
            rawJson = json;
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool HasJsonProperty(string json, string propertyName)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (JsonException)
        {
            // Invalid JSON falls back to defaults as usual.
        }
        return false;
    }

    private static void WriteJson<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(value, JsonOptions);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, json);
        RestrictPermissions(temporaryPath);
        File.Move(temporaryPath, path, overwrite: true);
        RestrictPermissions(path);
    }

    private static void RestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Best effort only; configuration still works on file systems without Unix permissions.
        }
    }
}
