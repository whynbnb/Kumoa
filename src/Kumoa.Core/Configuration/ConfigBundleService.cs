using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>True when this bundle came from an encrypted master-lock configuration file.</summary>
    [JsonIgnore]
    public bool IsEncrypted { get; set; }
}

/// <summary>Outcome of merging an imported configuration bundle with the current local state.</summary>
public sealed record ConfigImportResult(
    SettingsModel Settings,
    ProviderStore Providers,
    bool IncludesSecrets,
    int ProviderCount,
    int PreservedSecrets);

/// <summary>Raised when an encrypted configuration file is imported without a master password.</summary>
public sealed class ConfigBundlePasswordRequiredException : Exception
{
    public ConfigBundlePasswordRequiredException()
        : base("This configuration file is encrypted; a master password is required.")
    {
    }
}

/// <summary>Raised when decrypting an encrypted configuration file fails (wrong password or tampered data).</summary>
public sealed class ConfigBundleWrongPasswordException : Exception
{
    public ConfigBundleWrongPasswordException()
        : base("Wrong master password or the configuration file is damaged.")
    {
    }

    public ConfigBundleWrongPasswordException(Exception innerException)
        : base("Wrong master password or the configuration file is damaged.", innerException)
    {
    }
}

/// <summary>
/// Exports and imports a portable configuration pack. New exports always include the complete
/// miscellaneous configuration (AI providers and keys, GitHub token, proxy, folder/Samba sync
/// target and credentials, preferences) and are encrypted with a user-provided master password:
/// PBKDF2-HMAC-SHA256 derives a 256-bit key from the password and a random salt, then AES-256-GCM
/// encrypts and authenticates the bundle. Legacy plaintext configuration files remain importable.
/// </summary>
public static class ConfigBundleService
{
    public const int CurrentFormatVersion = 1;

    public const string EncryptedConfigFormat = "kumoa-config-encrypted";
    public const int CurrentEnvelopeVersion = 1;
    public const string CipherName = "AES-256-GCM";
    public const string KdfName = "PBKDF2-HMAC-SHA256";
    public const int DefaultKdfIterations = 600_000;
    public const int MinMasterPasswordLength = 8;

    private const int KeySize = 32;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private sealed class EncryptedConfigEnvelope
    {
        public string Format { get; set; } = string.Empty;
        public int FormatVersion { get; set; }
        public string Cipher { get; set; } = string.Empty;
        public string Kdf { get; set; } = string.Empty;
        public int KdfIterations { get; set; }
        public string Salt { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string Ciphertext { get; set; } = string.Empty;
    }

    /// <summary>
    /// Legacy/plaintext export used for backward compatibility and secret-free shares. New UI
    /// exports use <see cref="ExportEncrypted"/> with a master password.
    /// </summary>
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
        storedSettings.LibrarySyncSmbPassword = includeSecrets ? settings.LibrarySyncSmbPassword ?? string.Empty : string.Empty;

        var bundle = BuildBundle(storedSettings, providers, includeSecrets, appVersion, exportedAtUtc);
        return JsonSerializer.Serialize(bundle, JsonOptions);
    }

    /// <summary>
    /// Builds a complete configuration bundle containing all settings and secrets, encrypts it with
    /// a key derived from the master password and returns the encrypted envelope JSON. The master
    /// password itself is never stored in the file.
    /// </summary>
    public static string ExportEncrypted(
        SettingsModel settings,
        ProviderStore providers,
        string masterPassword,
        string appVersion,
        DateTimeOffset? exportedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(masterPassword))
            throw new ArgumentException("A master password is required to export configuration.", nameof(masterPassword));

        var fullSettings = CloneSettings(settings);
        fullSettings.GitHubToken = settings.GitHubToken ?? string.Empty;
        fullSettings.ProxyUrl = settings.ProxyUrl ?? string.Empty;
        fullSettings.LibrarySyncSmbPassword = settings.LibrarySyncSmbPassword ?? string.Empty;
        var bundle = BuildBundle(fullSettings, providers, includeSecrets: true, appVersion, exportedAtUtc);
        var innerJson = JsonSerializer.SerializeToUtf8Bytes(bundle, CompactJsonOptions);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[innerJson.Length];
        var key = DeriveKey(masterPassword, salt, DefaultKdfIterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, innerJson, ciphertext, tag, BuildAssociatedData());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var envelope = new EncryptedConfigEnvelope
        {
            Format = EncryptedConfigFormat,
            FormatVersion = CurrentEnvelopeVersion,
            Cipher = CipherName,
            Kdf = KdfName,
            KdfIterations = DefaultKdfIterations,
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ciphertext = Convert.ToBase64String(ciphertext),
        };
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    /// <summary>Returns true when the JSON looks like an encrypted configuration envelope.</summary>
    public static bool IsEncrypted(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var hasFormat = false;
            var hasCiphertext = false;
            var hasSalt = false;
            var hasNonce = false;
            var hasTag = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "format", StringComparison.OrdinalIgnoreCase))
                {
                    hasFormat = property.Value.ValueKind == JsonValueKind.String &&
                                string.Equals(property.Value.GetString(), EncryptedConfigFormat, StringComparison.OrdinalIgnoreCase);
                }
                else if (string.Equals(property.Name, "ciphertext", StringComparison.OrdinalIgnoreCase))
                    hasCiphertext = property.Value.ValueKind == JsonValueKind.String;
                else if (string.Equals(property.Name, "salt", StringComparison.OrdinalIgnoreCase))
                    hasSalt = property.Value.ValueKind == JsonValueKind.String;
                else if (string.Equals(property.Name, "nonce", StringComparison.OrdinalIgnoreCase))
                    hasNonce = property.Value.ValueKind == JsonValueKind.String;
                else if (string.Equals(property.Name, "tag", StringComparison.OrdinalIgnoreCase))
                    hasTag = property.Value.ValueKind == JsonValueKind.String;
            }
            return hasFormat || (hasCiphertext && hasSalt && hasNonce && hasTag);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses either an encrypted configuration file (requires the master password) or a legacy
    /// plaintext configuration bundle.
    /// </summary>
    public static ConfigBundle Parse(string json, string? masterPassword = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("The configuration file is empty.");
        return IsEncrypted(json) ? DecryptEnvelope(json, masterPassword) : ParsePlain(json);
    }

    private static ConfigBundle DecryptEnvelope(string json, string? masterPassword)
    {
        EncryptedConfigEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EncryptedConfigEnvelope>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The configuration file is not valid JSON.", ex);
        }
        if (envelope is null)
            throw new InvalidDataException("The configuration file is empty.");
        if (!string.Equals(envelope.Format, EncryptedConfigFormat, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported encrypted configuration format.");
        if (envelope.FormatVersion <= 0 || envelope.FormatVersion > CurrentEnvelopeVersion)
            throw new InvalidDataException($"Unsupported encrypted configuration format version: {envelope.FormatVersion}.");
        if (!string.Equals(envelope.Cipher, CipherName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported configuration cipher: {envelope.Cipher}.");
        if (!string.Equals(envelope.Kdf, KdfName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported configuration key derivation: {envelope.Kdf}.");
        if (envelope.KdfIterations <= 0 || envelope.KdfIterations > 10_000_000)
            throw new InvalidDataException("Invalid configuration key derivation iterations.");

        byte[] salt;
        byte[] nonce;
        byte[] tag;
        byte[] ciphertext;
        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Nonce);
            tag = Convert.FromBase64String(envelope.Tag);
            ciphertext = Convert.FromBase64String(envelope.Ciphertext);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("The encrypted configuration file is malformed.", ex);
        }
        if (salt.Length < SaltSize || nonce.Length != NonceSize || tag.Length != TagSize || ciphertext.Length == 0)
            throw new InvalidDataException("The encrypted configuration file is malformed.");
        if (string.IsNullOrEmpty(masterPassword))
            throw new ConfigBundlePasswordRequiredException();

        var key = DeriveKey(masterPassword, salt, envelope.KdfIterations);
        try
        {
            var plaintext = new byte[ciphertext.Length];
            try
            {
                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(nonce, ciphertext, tag, plaintext, BuildAssociatedData());
            }
            catch (CryptographicException ex)
            {
                throw new ConfigBundleWrongPasswordException(ex);
            }
            var innerJson = Encoding.UTF8.GetString(plaintext);
            var bundle = ParsePlain(innerJson);
            bundle.IsEncrypted = true;
            return bundle;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static ConfigBundle ParsePlain(string json)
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

    private static ConfigBundle BuildBundle(
        SettingsModel storedSettings,
        ProviderStore providers,
        bool includeSecrets,
        string appVersion,
        DateTimeOffset? exportedAtUtc)
    {
        var storedProviders = new ProviderStore
        {
            Providers = (providers.Providers ?? []).Select(provider =>
            {
                var copy = provider.Clone();
                copy.ApiKey = includeSecrets ? provider.ApiKey ?? string.Empty : string.Empty;
                return copy;
            }).ToList(),
        };

        return new ConfigBundle
        {
            FormatVersion = CurrentFormatVersion,
            ExportedAtUtc = exportedAtUtc ?? DateTimeOffset.UtcNow,
            AppVersion = appVersion ?? string.Empty,
            IncludesSecrets = includeSecrets,
            Settings = storedSettings,
            Providers = storedProviders,
        };
    }

    private static byte[] DeriveKey(string masterPassword, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(masterPassword),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            KeySize);

    private static byte[] BuildAssociatedData()
        => Encoding.UTF8.GetBytes($"{EncryptedConfigFormat}:v{CurrentEnvelopeVersion}");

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
        settings.LibrarySyncKind = LibrarySyncTargetKinds.Normalize(settings.LibrarySyncKind);
        settings.LibrarySyncPath ??= string.Empty;
        settings.LibrarySyncSmbDomain ??= string.Empty;
        settings.LibrarySyncSmbUsername ??= string.Empty;
        settings.LibrarySyncSmbPassword ??= string.Empty;

        var preserved = 0;
        if (!bundle.IncludesSecrets)
        {
            if (string.IsNullOrEmpty(settings.GitHubToken) &&
                !string.IsNullOrEmpty(currentSettings.GitHubToken))
            {
                settings.GitHubToken = currentSettings.GitHubToken;
                preserved++;
            }
            if (string.IsNullOrEmpty(settings.LibrarySyncSmbPassword) &&
                !string.IsNullOrEmpty(currentSettings.LibrarySyncSmbPassword))
            {
                settings.LibrarySyncSmbPassword = currentSettings.LibrarySyncSmbPassword;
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
        LibrarySyncKind = LibrarySyncTargetKinds.Normalize(source.LibrarySyncKind),
        LibrarySyncPath = source.LibrarySyncPath ?? string.Empty,
        LibrarySyncSmbDomain = source.LibrarySyncSmbDomain ?? string.Empty,
        LibrarySyncSmbUsername = source.LibrarySyncSmbUsername ?? string.Empty,
        LibrarySyncSmbPassword = source.LibrarySyncSmbPassword ?? string.Empty,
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
