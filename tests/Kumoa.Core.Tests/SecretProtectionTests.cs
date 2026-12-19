using System.Security.Cryptography;
using System.Text.Json;
using Kumoa.Core.Configuration;
using Kumoa.Core.Models;

namespace Kumoa.Core.Tests;

public class SecretProtectionTests
{
    [Fact]
    public void SecretProtector_RoundTripsAndUsesFreshNonces()
    {
        using var temp = new TempDirectory();
        var protector = new SecretProtector(Path.Combine(temp.Path, "secret.key"));

        var encrypted = protector.Protect("sk-secret-value");
        Assert.StartsWith(SecretProtector.Prefix, encrypted);
        Assert.DoesNotContain("sk-secret-value", encrypted);
        Assert.Equal("sk-secret-value", protector.Unprotect(encrypted));

        var again = protector.Protect("sk-secret-value");
        Assert.NotEqual(encrypted, again); // random nonce per value
        Assert.Equal("sk-secret-value", protector.Unprotect(again));

        // Legacy plaintext values pass through and are not double-protected.
        Assert.Equal("legacy", protector.Unprotect("legacy"));
        Assert.Equal(encrypted, protector.Protect(encrypted));
        Assert.Equal(string.Empty, protector.Unprotect(string.Empty));
        Assert.Equal(string.Empty, protector.Protect(null));

        Assert.True(File.Exists(Path.Combine(temp.Path, "secret.key")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(temp.Path, "secret.key")));
        }
    }

    [Fact]
    public void SecretProtector_MissingOrWrongKeyReturnsEmptyInsteadOfThrowing()
    {
        using var temp = new TempDirectory();
        var keyPath = Path.Combine(temp.Path, "secret.key");
        var protector = new SecretProtector(keyPath);
        var encrypted = protector.Protect("top-secret");

        // A different installation's key cannot decrypt the value.
        var other = new SecretProtector(Path.Combine(temp.Path, "other.key"));
        Assert.Equal(string.Empty, other.Unprotect(encrypted));
        Assert.Equal(string.Empty, protector.Unprotect("enc:v1:not-base64"));
        Assert.Equal(string.Empty, protector.Unprotect(SecretProtector.Prefix + Convert.ToBase64String(new byte[4])));
    }

    [Fact]
    public void SettingsStore_EncryptsSecretsAtRest_AndLoadsLegacyPlaintext()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new SettingsStore(paths);
        var settings = new SettingsModel
        {
            ActiveProviderId = "p1",
            GitHubToken = "ghp_plain_token",
            ProxyUrl = "socks5://alice:p%40ss@proxy.example:1080",
        };
        var provider = new LlmProviderConfig
        {
            Id = "p1", Name = "P", BaseUrl = "http://localhost:11434/v1", ApiKey = "sk-plain-key", Model = "m",
            Temperature = 0.2, ContextLength = 4096, Concurrency = 2,
        };
        var providers = new ProviderStore { Providers = [provider] };

        store.SaveSettings(settings);
        store.SaveProviders(providers);

        var settingsJson = File.ReadAllText(paths.SettingsPath);
        var providersJson = File.ReadAllText(paths.ProvidersPath);
        Assert.DoesNotContain("ghp_plain_token", settingsJson);
        Assert.DoesNotContain("p%40ss", settingsJson);
        Assert.DoesNotContain("proxy.example", settingsJson);
        Assert.DoesNotContain("sk-plain-key", providersJson);
        Assert.Contains(SecretProtector.Prefix, settingsJson);
        Assert.Contains(SecretProtector.Prefix, providersJson);

        // In-memory objects are not mutated to ciphertext by saving.
        Assert.Equal("ghp_plain_token", settings.GitHubToken);
        Assert.Equal("sk-plain-key", provider.ApiKey);
        Assert.Equal("socks5://alice:p%40ss@proxy.example:1080", settings.ProxyUrl);

        var loaded = store.LoadSettings();
        Assert.Equal("ghp_plain_token", loaded.GitHubToken);
        Assert.Equal("socks5://alice:p%40ss@proxy.example:1080", loaded.ProxyUrl);
        var loadedProvider = Assert.Single(store.LoadProviders().Providers);
        Assert.Equal("sk-plain-key", loadedProvider.ApiKey);
        Assert.Equal(0.2, loadedProvider.Temperature);
        Assert.Equal(4096, loadedProvider.ContextLength);
        Assert.Equal(2, loadedProvider.Concurrency);
    }

    [Fact]
    public void SettingsStore_ReadsLegacyPlaintextFiles_ThenEncryptsOnNextSave()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(paths.SettingsPath, """
            { "language": "en-US", "theme": "Dark", "gitHubToken": "ghp_legacy", "proxyUrl": "http://user:pass@proxy.example:8080" }
            """);
        File.WriteAllText(paths.ProvidersPath, """
            { "providers": [ { "id": "p1", "name": "Legacy", "baseUrl": "http://localhost:11434/v1", "apiKey": "sk-legacy", "model": "m" } ] }
            """);

        var store = new SettingsStore(paths);
        var settings = store.LoadSettings();
        Assert.Equal("ghp_legacy", settings.GitHubToken);
        Assert.Equal("http://user:pass@proxy.example:8080", settings.ProxyUrl);
        var providers = store.LoadProviders();
        Assert.Equal("sk-legacy", Assert.Single(providers.Providers).ApiKey);

        store.SaveSettings(settings);
        store.SaveProviders(providers);
        Assert.DoesNotContain("ghp_legacy", File.ReadAllText(paths.SettingsPath));
        Assert.DoesNotContain("sk-legacy", File.ReadAllText(paths.ProvidersPath));
        Assert.Equal("ghp_legacy", store.LoadSettings().GitHubToken);
        Assert.Equal("sk-legacy", store.LoadProviders().Providers[0].ApiKey);
    }
}
