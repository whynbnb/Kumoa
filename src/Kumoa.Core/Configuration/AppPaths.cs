using System.Globalization;

namespace Kumoa.Core.Configuration;

/// <summary>Resolves where Kumoa keeps its local database and configuration.</summary>
public sealed class AppPaths
{
    public const string DataDirectoryEnvironmentVariable = "KUMOA_DATA_DIR";

    public AppPaths(string? rootDirectory = null)
    {
        var overridden = rootDirectory;
        if (string.IsNullOrWhiteSpace(overridden))
            overridden = Environment.GetEnvironmentVariable(DataDirectoryEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(overridden))
            overridden = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kumoa");

        RootDirectory = overridden;
    }

    public string RootDirectory { get; }
    public string DatabasePath => Path.Combine(RootDirectory, "kumoa.db");
    public string SettingsPath => Path.Combine(RootDirectory, "settings.json");
    public string ProvidersPath => Path.Combine(RootDirectory, "providers.json");
    public string SecretKeyPath => Path.Combine(RootDirectory, "secret.key");
    public string SnapshotsDirectory => Path.Combine(RootDirectory, "snapshots");
    public string SyncDirectory => Path.Combine(RootDirectory, "sync");
    public string LibrarySyncStatePath => Path.Combine(SyncDirectory, "state.json");
    public string LibrarySyncBasePath => Path.Combine(SyncDirectory, "base.json.gz");

    public static string DefaultLanguage()
        => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh-CN"
            : "en-US";
}
