using System.Text.Json;
using Kumoa.Core.Models;

namespace Kumoa.Core.Configuration;

/// <summary>Loads and atomically saves local JSON configuration files with restricted permissions.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly AppPaths _paths;

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
    }

    public AppPaths Paths => _paths;

    public SettingsModel LoadSettings()
    {
        var settings = ReadJson<SettingsModel>(_paths.SettingsPath) ?? new SettingsModel
        {
            Language = AppPaths.DefaultLanguage(),
        };

        if (settings.Language is not ("zh-CN" or "en-US"))
            settings.Language = AppPaths.DefaultLanguage();
        if (settings.Theme is not ("System" or "Light" or "Dark"))
            settings.Theme = "System";
        settings.ActiveProviderId ??= string.Empty;
        settings.GitHubToken ??= string.Empty;
        settings.ProxyUrl ??= string.Empty;
        settings.CustomAnalysisPrompt ??= string.Empty;
        settings.AnalysisCategories = (settings.AnalysisCategories ?? [])
            .Select(c => (c ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();
        return settings;
    }

    public void SaveSettings(SettingsModel settings) => WriteJson(_paths.SettingsPath, settings);

    public ProviderStore LoadProviders()
    {
        var store = ReadJson<ProviderStore>(_paths.ProvidersPath) ?? new ProviderStore();
        store.Providers ??= [];
        foreach (var provider in store.Providers)
        {
            provider.Id = string.IsNullOrWhiteSpace(provider.Id) ? Guid.NewGuid().ToString("N") : provider.Id;
            provider.Name ??= string.Empty;
            provider.BaseUrl ??= string.Empty;
            provider.ApiKey ??= string.Empty;
            provider.Model ??= string.Empty;
        }

        return store;
    }

    public void SaveProviders(ProviderStore store) => WriteJson(_paths.ProvidersPath, store);

    private static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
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
