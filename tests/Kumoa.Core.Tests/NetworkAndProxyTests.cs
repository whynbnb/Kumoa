using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Kumoa.Core.Configuration;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Kumoa.Core.Services;

namespace Kumoa.Core.Tests;

public class ProxySettingsTests
{
    [Theory]
    [InlineData("http://127.0.0.1:7890", "http://127.0.0.1:7890")]
    [InlineData("socks5://127.0.0.1:1080", "socks5://127.0.0.1:1080")]
    [InlineData("socks5h://proxy.local:1080", "socks5://proxy.local:1080")]
    [InlineData("socks://proxy.local:1081", "socks5://proxy.local:1081")]
    [InlineData("  HTTP://Proxy.Example:8080/  ", "http://proxy.example:8080")]
    public void TryNormalize_AcceptsHttpAndSocks5Schemes(string raw, string expected)
    {
        Assert.True(ProxySettingsValidator.TryNormalize(raw, out var normalized, out var uri));
        Assert.Equal(expected, normalized);
        Assert.NotNull(uri);
    }

    [Fact]
    public void TryNormalize_AppliesDefaultPortsPerScheme()
    {
        Assert.True(ProxySettingsValidator.TryNormalize("http://proxy.example", out var http, out _));
        Assert.Equal(80, new Uri(http).Port);
        Assert.True(ProxySettingsValidator.TryNormalize("https://proxy.example", out var https, out _));
        Assert.Equal(443, new Uri(https).Port);
        Assert.True(ProxySettingsValidator.TryNormalize("socks5://proxy.example", out var socks, out _));
        Assert.Equal(1080, new Uri(socks).Port);
    }

    [Fact]
    public void TryNormalize_PreservesCredentialsAndStripsPathAndQuery()
    {
        Assert.True(ProxySettingsValidator.TryNormalize("http://alice:p%40ss@proxy.example:8080/some/path?x=1#frag", out var normalized, out var uri));

        Assert.Equal("http", uri!.Scheme);
        Assert.Equal("proxy.example", uri.Host);
        Assert.Equal(8080, uri.Port);
        var userInfo = uri.UserInfo.Split(':', 2);
        Assert.Equal("alice", Uri.UnescapeDataString(userInfo[0]));
        Assert.Equal("p@ss", Uri.UnescapeDataString(userInfo[1]));
        Assert.StartsWith("http://alice:", normalized, StringComparison.Ordinal);
        Assert.Contains("@proxy.example:8080", normalized, StringComparison.Ordinal);
        Assert.DoesNotContain("some/path", normalized, StringComparison.Ordinal);

        var proxy = Assert.IsType<WebProxy>(ProxyHttpClientFactory.ResolveProxy(new ProxyOptions(normalized, BypassLocal: false)));
        var credential = Assert.IsType<NetworkCredential>(proxy.Credentials);
        Assert.Equal("alice", credential.UserName);
        Assert.Equal("p@ss", credential.Password);
        var address = proxy.GetProxy(new Uri("https://github.com/"));
        Assert.Equal("proxy.example", address!.Host);
        Assert.Equal(8080, address.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("127.0.0.1:7890")]
    [InlineData("ftp://127.0.0.1:21")]
    [InlineData("socks4://127.0.0.1:1080")]
    [InlineData("http://")]
    [InlineData("http://:8080")]
    [InlineData("not a proxy")]
    public void TryNormalize_RejectsUnsupportedOrMalformedValues(string raw)
    {
        Assert.False(ProxySettingsValidator.TryNormalize(raw, out var normalized, out var uri));
        Assert.Equal(string.Empty, normalized);
        Assert.Null(uri);
    }

    [Fact]
    public void ResolveProxy_ReturnsNullWhenMasterSwitchOffOrUrlEmpty_AndExplicitProxyOtherwise()
    {
        Assert.Null(ProxyHttpClientFactory.ResolveProxy(new ProxyOptions("", true)));
        Assert.Null(ProxyHttpClientFactory.ResolveProxy(new ProxyOptions("http://127.0.0.1:7890", true, Enabled: false)));
        Assert.Null(ProxyHttpClientFactory.ResolveProxy(new ProxyOptions("not a proxy", true)));
        Assert.IsType<WebProxy>(ProxyHttpClientFactory.ResolveProxy(new ProxyOptions("socks5://127.0.0.1:1080", BypassLocal: false)));
        Assert.IsType<BypassLocalWebProxy>(ProxyHttpClientFactory.ResolveProxy(new ProxyOptions("http://127.0.0.1:7890", BypassLocal: true)));
    }

    [Fact]
    public void ProxyPriorities_NormalizeUnknownValuesToPreferProxy()
    {
        Assert.Equal(ProxyPriorities.Always, ProxyPriorities.Normalize(" ALWAYS "));
        Assert.Equal(ProxyPriorities.PreferProxy, ProxyPriorities.Normalize("prefer-proxy"));
        Assert.Equal(ProxyPriorities.PreferDirect, ProxyPriorities.Normalize("prefer-direct"));
        Assert.Equal(ProxyPriorities.PreferProxy, ProxyPriorities.Normalize(""));
        Assert.Equal(ProxyPriorities.PreferProxy, ProxyPriorities.Normalize("unknown"));
    }

    [Fact]
    public void ProxyOptions_FromSettings_RespectsMasterSwitchAndPriority()
    {
        var disabled = ProxyOptions.FromSettings(new SettingsModel
        {
            ProxyEnabled = false,
            ProxyUrl = "http://127.0.0.1:7890",
            ProxyPriority = ProxyPriorities.Always,
        });
        Assert.False(disabled.IsExplicit);
        Assert.Null(ProxyHttpClientFactory.ResolveProxy(disabled));

        var enabled = ProxyOptions.FromSettings(new SettingsModel
        {
            ProxyEnabled = true,
            ProxyUrl = "http://127.0.0.1:7890",
        });
        Assert.True(enabled.IsExplicit);
        Assert.Equal(ProxyPriorities.PreferProxy, enabled.NormalizedPriority);
        Assert.NotNull(ProxyHttpClientFactory.ResolveProxy(enabled));
    }

    [Fact]
    public async Task PreferProxy_UsesProxyWhenAvailable()
    {
        await using var proxy = new TinyHttpServer((_, _, _) => "via-proxy");
        var options = new ProxyOptions(
            $"http://127.0.0.1:{proxy.Port}",
            BypassLocal: false,
            Enabled: true,
            Priority: ProxyPriorities.PreferProxy);
        using var client = ProxyHttpClientFactory.CreateHttpClient(options, TimeSpan.FromSeconds(10));

        var body = await client.GetStringAsync("http://example.invalid/resource");

        Assert.Equal("via-proxy", body);
        Assert.Equal(1, proxy.Hits);
    }

    [Fact]
    public async Task PreferProxy_FallsBackToDirectWhenProxyUnavailable()
    {
        await using var target = new TinyHttpServer((_, _, _) => "direct");
        var deadProxyPort = GetUnusedPort();
        var options = new ProxyOptions(
            $"http://127.0.0.1:{deadProxyPort}",
            BypassLocal: false,
            Enabled: true,
            Priority: ProxyPriorities.PreferProxy);
        using var client = ProxyHttpClientFactory.CreateHttpClient(options, TimeSpan.FromSeconds(10));

        var body = await client.GetStringAsync($"http://127.0.0.1:{target.Port}/hello");

        Assert.Equal("direct", body);
        Assert.Equal(1, target.Hits);
    }

    [Fact]
    public async Task AlwaysProxy_FailsWithoutFallingBackToDirect()
    {
        await using var target = new TinyHttpServer((_, _, _) => "direct");
        var deadProxyPort = GetUnusedPort();
        var options = new ProxyOptions(
            $"http://127.0.0.1:{deadProxyPort}",
            BypassLocal: false,
            Enabled: true,
            Priority: ProxyPriorities.Always);
        using var client = ProxyHttpClientFactory.CreateHttpClient(options, TimeSpan.FromSeconds(5));

        await Assert.ThrowsAnyAsync<Exception>(() => client.GetStringAsync($"http://127.0.0.1:{target.Port}/"));
        Assert.Equal(0, target.Hits);
    }

    [Fact]
    public async Task PreferDirect_UsesDirectWhenAvailable()
    {
        await using var target = new TinyHttpServer((_, _, _) => "direct");
        await using var proxy = new TinyHttpServer((_, _, _) => "via-proxy");
        var options = new ProxyOptions(
            $"http://127.0.0.1:{proxy.Port}",
            BypassLocal: false,
            Enabled: true,
            Priority: ProxyPriorities.PreferDirect);
        using var client = ProxyHttpClientFactory.CreateHttpClient(options, TimeSpan.FromSeconds(10));

        var body = await client.GetStringAsync($"http://127.0.0.1:{target.Port}/");

        Assert.Equal("direct", body);
        Assert.Equal(1, target.Hits);
        Assert.Equal(0, proxy.Hits);
    }

    [Fact]
    public async Task PreferDirect_FallsBackToProxyWhenDirectFails()
    {
        await using var proxy = new TinyHttpServer((_, _, _) => "via-proxy");
        var closedTargetPort = GetUnusedPort();
        var options = new ProxyOptions(
            $"http://127.0.0.1:{proxy.Port}",
            BypassLocal: false,
            Enabled: true,
            Priority: ProxyPriorities.PreferDirect);
        using var client = ProxyHttpClientFactory.CreateHttpClient(options, TimeSpan.FromSeconds(10));

        var body = await client.GetStringAsync($"http://127.0.0.1:{closedTargetPort}/x");

        Assert.Equal("via-proxy", body);
        Assert.Equal(1, proxy.Hits);
    }

    [Fact]
    public async Task ProxyFailover_ReplaysRequestBodyOnFallback()
    {
        await using var target = new TinyHttpServer((method, _, body) => $"{method}:{body}");
        var deadProxyPort = GetUnusedPort();
        var options = new ProxyOptions(
            $"http://127.0.0.1:{deadProxyPort}",
            BypassLocal: false,
            Enabled: true,
            Priority: ProxyPriorities.PreferProxy);
        using var client = ProxyHttpClientFactory.CreateHttpClient(options, TimeSpan.FromSeconds(10));

        using var response = await client.PostAsync(
            $"http://127.0.0.1:{target.Port}/submit",
            new StringContent("payload-123", Encoding.UTF8, "text/plain"));
        var text = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("POST:payload-123", text);
    }

    private static int GetUnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class TinyHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<string, string, string, string> _respond;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private int _hits;
        private string _lastBody = string.Empty;

        public TinyHttpServer(Func<string, string, string, string> respond)
        {
            _respond = respond;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public int Hits => Volatile.Read(ref _hits);
        public string LastBody => Volatile.Read(ref _lastBody);

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    break;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    var buffer = new byte[8192];
                    var total = 0;
                    var headerEnd = -1;
                    while (headerEnd < 0 && total < buffer.Length)
                    {
                        var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total));
                        if (read == 0)
                            return;
                        total += read;
                        headerEnd = FindHeaderEnd(buffer, total);
                    }

                    var headerLength = headerEnd >= 0 ? headerEnd : total;
                    var headerText = Encoding.ASCII.GetString(buffer, 0, headerLength);
                    var lines = headerText.Split("\r\n");
                    var requestLine = lines[0].Split(' ');
                    var method = requestLine.ElementAtOrDefault(0) ?? "GET";
                    var target = requestLine.ElementAtOrDefault(1) ?? "/";
                    var contentLength = 0;
                    foreach (var line in lines.Skip(1))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(line["Content-Length:".Length..].Trim(), out var length))
                        {
                            contentLength = length;
                        }
                    }

                    var bodyStart = headerEnd >= 0 ? headerEnd + 4 : total;
                    var bodyBuffer = new byte[contentLength];
                    var available = Math.Min(contentLength, total - bodyStart);
                    if (available > 0)
                        Array.Copy(buffer, bodyStart, bodyBuffer, 0, available);
                    var offset = available;
                    while (offset < contentLength)
                    {
                        var read = await stream.ReadAsync(bodyBuffer.AsMemory(offset, contentLength - offset));
                        if (read == 0)
                            break;
                        offset += read;
                    }
                    var body = Encoding.UTF8.GetString(bodyBuffer, 0, offset);
                    Volatile.Write(ref _lastBody, body);
                    Interlocked.Increment(ref _hits);

                    var payload = Encoding.UTF8.GetBytes(_respond(method, target, body));
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header);
                    await stream.WriteAsync(payload);
                    await stream.FlushAsync();
                }
                catch
                {
                    // Test server is best effort; the assertion observes missing responses.
                }
            }
        }

        private static int FindHeaderEnd(byte[] buffer, int length)
        {
            for (var i = 0; i <= length - 4; i++)
            {
                if (buffer[i] == (byte)'\r' && buffer[i + 1] == (byte)'\n' &&
                    buffer[i + 2] == (byte)'\r' && buffer[i + 3] == (byte)'\n')
                {
                    return i;
                }
            }
            return -1;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                await _loop;
            }
            catch
            {
                // Ignore shutdown errors in tests.
            }
            _cts.Dispose();
        }
    }

    [Fact]
    public void BypassLocalWebProxy_BypassesLoopbackAndPrivateNetworks()
    {
        var inner = new WebProxy("http://127.0.0.1:7890");
        var proxy = new BypassLocalWebProxy(inner);

        var bypassed = new[]
        {
            "http://localhost:11434/", "http://127.0.0.1:3425/v1", "http://192.168.1.50:3425/v1",
            "http://10.1.2.3/", "http://172.16.0.1/", "http://172.31.255.254/", "http://169.254.1.1/",
            "http://[::1]:8080/", "http://[fd12:3456::1]/", "http://my-mac.local/",
        };
        foreach (var url in bypassed)
            Assert.True(proxy.IsBypassed(new Uri(url)), $"Expected {url} to bypass the proxy");

        var proxied = new[]
        {
            "https://api.github.com/", "https://api.openai.com/v1", "https://8.8.8.8/",
            "http://172.15.0.1/", "http://172.32.0.1/", "http://192.169.1.1/", "http://11.0.0.1/",
        };
        foreach (var url in proxied)
        {
            var uri = new Uri(url);
            Assert.False(proxy.IsBypassed(uri), $"Expected {url} to use the proxy");
            Assert.Equal(7890, proxy.GetProxy(uri)!.Port);
        }
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("printer.local", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("192.168.0.10", true)]
    [InlineData("172.20.1.1", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("github.com", false)]
    [InlineData("172.40.0.1", false)]
    public void IsLocalOrPrivateHost_ClassifiesAddresses(string host, bool expected)
        => Assert.Equal(expected, ProxyHttpClientFactory.IsLocalOrPrivateHost(host));

    [Fact]
    public void CreateHttpClient_ReturnsUsableClientWithTimeout()
    {
        using var client = ProxyHttpClientFactory.CreateHttpClient(new ProxyOptions("", true), TimeSpan.FromSeconds(12));
        Assert.Equal(TimeSpan.FromSeconds(12), client.Timeout);
    }
}

public class SettingsStoreTests
{
    [Fact]
    public void Settings_RoundTripIncludingProxyAndGitHubFields()
    {
        using var temp = new TempDirectory();
        var store = new SettingsStore(new AppPaths(temp.Path));

        var settings = new SettingsModel
        {
            Language = "en-US",
            Theme = "Dark",
            ActiveProviderId = "p1",
            FetchPageMetadata = false,
            BrowserRenderFallback = false,
            AutoAnalyzeAfterImport = true,
            FocusImportedLink = false,
            UseNativeTitleBar = true,
            CollapsedFolderIds = ["folder-a", "folder-b", " folder-a "],
            CollapsedVirtualFolderIds = ["virtual-a"],
            MainSubfoldersCollapsed = true,
            GitHubToken = "ghp_secret",
            ProxyEnabled = true,
            ProxyUrl = "socks5://127.0.0.1:1080",
            ProxyPriority = ProxyPriorities.Always,
            ProxyBypassLocal = false,
        };
        store.SaveSettings(settings);

        var loaded = store.LoadSettings();
        Assert.Equal("en-US", loaded.Language);
        Assert.Equal("Dark", loaded.Theme);
        Assert.Equal("p1", loaded.ActiveProviderId);
        Assert.False(loaded.FetchPageMetadata);
        Assert.False(loaded.BrowserRenderFallback);
        Assert.True(loaded.AutoAnalyzeAfterImport);
        Assert.False(loaded.FocusImportedLink);
        Assert.True(loaded.UseNativeTitleBar);
        Assert.Equal(["folder-a", "folder-b"], loaded.CollapsedFolderIds);
        Assert.Equal(["virtual-a"], loaded.CollapsedVirtualFolderIds);
        Assert.True(loaded.MainSubfoldersCollapsed);
        Assert.Equal("ghp_secret", loaded.GitHubToken);
        Assert.Equal("socks5://127.0.0.1:1080", loaded.ProxyUrl);
        Assert.True(loaded.ProxyEnabled);
        Assert.Equal(ProxyPriorities.Always, loaded.ProxyPriority);
        Assert.False(loaded.ProxyBypassLocal);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(temp.Path, "settings.json")));
        }
    }

    [Fact]
    public void SettingsModel_FocusImportedLinkDefaultsToTrue()
    {
        Assert.True(new SettingsModel().FocusImportedLink);
    }

    [Fact]
    public void SettingsModel_UseNativeTitleBarDefaultsToFalse()
    {
        Assert.False(new SettingsModel().UseNativeTitleBar);
    }

    [Fact]
    public void SettingsStore_MissingCollapsedFolderStateDefaultsToAllExpanded()
    {
        using var temp = new TempDirectory();
        var store = new SettingsStore(new AppPaths(temp.Path));

        var loaded = store.LoadSettings();

        Assert.Empty(loaded.CollapsedFolderIds);
        Assert.Empty(loaded.CollapsedVirtualFolderIds);
    }

    [Fact]
    public void SettingsStore_MigratesLegacySettingsWithoutProxyEnabled()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(paths.SettingsPath, """{"language":"zh-CN","theme":"Dark","proxyUrl":"http://127.0.0.1:7890"}""");
        var store = new SettingsStore(paths);

        var loaded = store.LoadSettings();

        Assert.True(loaded.ProxyEnabled);
        Assert.Equal("http://127.0.0.1:7890", loaded.ProxyUrl);
        Assert.Equal(ProxyPriorities.PreferProxy, loaded.ProxyPriority);
    }

    [Fact]
    public void SettingsStore_PreservesExplicitlyDisabledProxy()
    {
        using var temp = new TempDirectory();
        var store = new SettingsStore(new AppPaths(temp.Path));
        store.SaveSettings(new SettingsModel
        {
            ProxyEnabled = false,
            ProxyUrl = "http://127.0.0.1:7890",
            ProxyPriority = ProxyPriorities.PreferDirect,
        });

        var loaded = store.LoadSettings();

        Assert.False(loaded.ProxyEnabled);
        Assert.Equal("http://127.0.0.1:7890", loaded.ProxyUrl);
        Assert.Equal(ProxyPriorities.PreferDirect, loaded.ProxyPriority);
    }

    [Fact]
    public void Providers_RoundTripAndKeepIdsAndKeys()
    {
        using var temp = new TempDirectory();
        var store = new SettingsStore(new AppPaths(temp.Path));
        var config = new LlmProviderConfig { Id = "fixed-id", Name = "Local", BaseUrl = "http://localhost:11434/v1", ApiKey = "k", Model = "qwen" };
        store.SaveProviders(new ProviderStore { Providers = [config] });

        var loaded = store.LoadProviders();
        var provider = Assert.Single(loaded.Providers);
        Assert.Equal("fixed-id", provider.Id);
        Assert.Equal("Local", provider.Name);
        Assert.Equal("http://localhost:11434/v1", provider.BaseUrl);
        Assert.Equal("k", provider.ApiKey);
        Assert.Equal("qwen", provider.Model);
    }

    [Fact]
    public void InvalidJsonOrUnknownValues_FallBackToSafeDefaults()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(Path.Combine(temp.Path, "settings.json"), "{ not valid json");
        File.WriteAllText(Path.Combine(temp.Path, "providers.json"), "[ broken");
        var store = new SettingsStore(new AppPaths(temp.Path));

        var settings = store.LoadSettings();
        Assert.Equal(AppPaths.DefaultLanguage(), settings.Language);
        Assert.Equal("System", settings.Theme);
        Assert.Equal(string.Empty, settings.ProxyUrl);
        Assert.True(settings.ProxyBypassLocal);
        Assert.Empty(store.LoadProviders().Providers);

        File.WriteAllText(Path.Combine(temp.Path, "settings.json"), """{"language":"fr-FR","theme":"Neon"}""");
        var sanitized = store.LoadSettings();
        Assert.Equal(AppPaths.DefaultLanguage(), sanitized.Language);
        Assert.Equal("System", sanitized.Theme);
    }
}

public class PageMetadataServiceTests
{
    [Fact]
    public void Extract_PrefersOpenGraphDescriptionAndStripsMarkupAndScripts()
    {
        const string html = """
            <html><head>
              <title> Fallback &amp; Title </title>
              <meta name="description" content="Plain meta description">
              <meta property="og:title" content="OG title">
              <meta property="og:description" content="OG description &amp; more">
              <meta property="og:site_name" content="Example Site">
            </head><body>
              <script>console.log('do not include')</script>
              <style>.hidden { display: none; }</style>
              <h1>Heading</h1><p>Hello <b>world</b>, this is the visible text.</p>
            </body></html>
            """;

        var metadata = PageMetadataService.Extract(html);

        Assert.Equal("Fallback & Title", metadata.Title);
        Assert.Equal("OG description & more", metadata.Description);
        Assert.Equal("Example Site", metadata.SiteName);
        Assert.Contains("Hello world", metadata.Excerpt);
        Assert.DoesNotContain("do not include", metadata.Excerpt);
        Assert.DoesNotContain("display: none", metadata.Excerpt);
        Assert.DoesNotContain("<b>", metadata.Excerpt);
    }

    [Fact]
    public async Task FetchAsync_ReadsHtmlAndRejectsNonHtmlContent()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/html")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><head><title>Fetched</title><meta name=\"description\" content=\"From HTTP\"></head><body>Body text</body></html>", Encoding.UTF8, "text/html"),
                };
            }

            if (request.RequestUri.AbsolutePath == "/json")
                return StubHttpMessageHandler.Json("""{"ok":true}""");

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var service = new PageMetadataService(new HttpClient(handler));

        var metadata = await service.FetchAsync(new Uri("https://example.com/html"));
        Assert.NotNull(metadata);
        Assert.Equal("Fetched", metadata!.Title);
        Assert.Equal("From HTTP", metadata.Description);
        Assert.Contains("Body text", metadata.Excerpt);

        Assert.Null(await service.FetchAsync(new Uri("https://example.com/json")));
        Assert.Null(await service.FetchAsync(new Uri("https://example.com/missing")));
    }

    [Fact]
    public void Extract_HandlesEmptyInput()
    {
        var metadata = PageMetadataService.Extract("");
        Assert.Equal(string.Empty, metadata.Title);
        Assert.Equal(string.Empty, metadata.Description);
        Assert.Equal(string.Empty, metadata.Excerpt);
    }
}

public class GitHubServiceTests
{
    private const string RepoJson = """
        {
          "name": "hello", "full_name": "octo/hello", "description": "A friendly greeting tool",
          "stargazers_count": 4321, "forks_count": 99, "language": "TypeScript",
          "topics": ["cli", "demo", ""], "license": { "spdx_id": "Apache-2.0" },
          "homepage": "https://hello.example.com", "default_branch": "main",
          "html_url": "https://github.com/octo/hello", "archived": true,
          "owner": { "login": "octo" }
        }
        """;

    [Fact]
    public async Task GetRepositoryAsync_ParsesMetadataAndSendsTokenAndHeaders()
    {
        var handler = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath == "/repos/octo/hello/languages"
                ? StubHttpMessageHandler.Json("""{"TypeScript": 600, "JavaScript": 300, "CSS": 100}""")
                : StubHttpMessageHandler.Json(RepoJson));
        var service = new GitHubService(new HttpClient(handler));

        var info = await service.GetRepositoryAsync("octo", "hello", "ghp_token");

        Assert.Equal("octo", info.Owner);
        Assert.Equal("hello", info.Name);
        Assert.Equal("octo/hello", info.FullName);
        Assert.Equal("A friendly greeting tool", info.Description);
        Assert.Equal(4321, info.Stars);
        Assert.Equal(99, info.Forks);
        Assert.Equal("TypeScript", info.Language);
        Assert.Equal(
            [new GitHubLanguageShare("TypeScript", 600), new GitHubLanguageShare("JavaScript", 300), new GitHubLanguageShare("CSS", 100)],
            info.Languages);
        Assert.Equal(["cli", "demo"], info.Topics);
        Assert.Equal("Apache-2.0", info.License);
        Assert.Equal("https://hello.example.com", info.Homepage);
        Assert.Equal("main", info.DefaultBranch);
        Assert.Equal("https://github.com/octo/hello", info.HtmlUrl);
        Assert.True(info.Archived);

        Assert.Equal(2, handler.RequestLog.Count);
        var request = handler.RequestLog[0];
        Assert.Equal("https://api.github.com/repos/octo/hello", request.Uri!.ToString());
        Assert.Equal("Bearer", request.AuthorizationScheme);
        Assert.Equal("ghp_token", request.AuthorizationParameter);
        Assert.Contains("github", request.Accept, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https://api.github.com/repos/octo/hello/languages", handler.RequestLog[1].Uri!.ToString());
        Assert.Equal("Bearer", handler.RequestLog[1].AuthorizationScheme);
    }

    [Fact]
    public async Task GetRepositoryAsync_UsesLanguageBreakdownAsPrimaryFallback_AndIgnoresFailures()
    {
        const string noLanguageRepo = """
            {
              "name": "hello", "full_name": "octo/hello", "description": "",
              "stargazers_count": 1, "forks_count": 0, "language": null,
              "topics": [], "license": null, "homepage": null, "default_branch": "main",
              "html_url": "https://github.com/octo/hello", "archived": false,
              "owner": { "login": "octo" }
            }
            """;
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/repos/octo/hello/languages")
                return StubHttpMessageHandler.Json("""{"Lua": 800, "C++": 1200, "Shell": 0, "Broken": "nope"}""");
            return StubHttpMessageHandler.Json(noLanguageRepo);
        });
        var service = new GitHubService(new HttpClient(handler));

        var info = await service.GetRepositoryAsync("octo", "hello", null);

        Assert.Equal("C++", info.Language);
        Assert.Equal(
            [new GitHubLanguageShare("C++", 1200), new GitHubLanguageShare("Lua", 800)],
            info.LanguageShares);

        // A failing /languages endpoint must not fail the repository fetch.
        var failing = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath == "/repos/octo/hello/languages"
                ? StubHttpMessageHandler.Json("""{"message":"boom"}""", HttpStatusCode.InternalServerError)
                : StubHttpMessageHandler.Json(noLanguageRepo));
        var fallbackInfo = await new GitHubService(new HttpClient(failing)).GetRepositoryAsync("octo", "hello", null);
        Assert.Equal(string.Empty, fallbackInfo.Language);
        Assert.Empty(fallbackInfo.LanguageShares);
    }

    [Fact]
    public async Task ApiErrors_DetectDmcaBlockFrom451Response()
    {
        var dmcaHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(
            """{"message":"Repository access blocked","block":{"reason":"dmca","html_url":"https://github.com/github/dmca"}}""",
            (HttpStatusCode)451));
        var dmcaService = new GitHubService(new HttpClient(dmcaHandler));
        var dmca = await Assert.ThrowsAsync<GitHubApiException>(() => dmcaService.GetRepositoryAsync("octo", "blocked", null));
        Assert.True(dmca.IsDmca);
        Assert.Equal((HttpStatusCode)451, dmca.StatusCode);
        Assert.Contains("Repository access blocked", dmca.Message);

        var otherHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(
            """{"message":"Repository access blocked","block":{"reason":"other"}}""",
            (HttpStatusCode)451));
        var otherService = new GitHubService(new HttpClient(otherHandler));
        var other = await Assert.ThrowsAsync<GitHubApiException>(() => otherService.GetRepositoryAsync("octo", "blocked", null));
        Assert.False(other.IsDmca);
    }

    [Fact]
    public async Task GetLatestActivityAsync_ParsesLatestReleaseAndDefaultBranchCommit()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/repos/octo/hello/releases/latest")
                return StubHttpMessageHandler.Json("""{"tag_name":"v2.1.0","published_at":"2026-05-01T12:30:00Z"}""");
            if (path == "/repos/octo/hello/commits")
                return StubHttpMessageHandler.Json("""[{"sha":"abcdef1234567890","commit":{"committer":{"date":"2026-06-02T08:15:00Z"}}}]""");
            return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        });
        var service = new GitHubService(new HttpClient(handler));

        var activity = await service.GetLatestActivityAsync("octo", "hello", "ghp_token", "main");

        Assert.Equal("v2.1.0", activity.LatestReleaseTag);
        Assert.Equal(DateTimeOffset.Parse("2026-05-01T12:30:00Z"), activity.LatestReleaseAtUtc);
        Assert.Equal(string.Empty, activity.LatestTag);
        Assert.Equal("abcdef1234567890", activity.LatestCommitSha);
        Assert.Equal(DateTimeOffset.Parse("2026-06-02T08:15:00Z"), activity.LatestCommitAtUtc);
        Assert.Equal(2, handler.RequestLog.Count);
        Assert.Equal("https://api.github.com/repos/octo/hello/releases/latest", handler.RequestLog[0].Uri!.ToString());
        Assert.Equal("https://api.github.com/repos/octo/hello/commits?per_page=1&sha=main", handler.RequestLog[1].Uri!.ToString());
    }

    [Fact]
    public async Task GetLatestActivityAsync_FallsBackToLatestTagWhenNoReleaseExists()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/repos/octo/hello/tags")
                return StubHttpMessageHandler.Json("""[{"name":"v1.0.0","commit":{"sha":"tagsha1234567"}}]""");
            if (path == "/repos/octo/hello/commits/tagsha1234567")
                return StubHttpMessageHandler.Json("""{"sha":"tagsha1234567","commit":{"committer":{"date":"2026-03-04T05:06:07Z"}}}""");
            if (path == "/repos/octo/hello/commits")
                return StubHttpMessageHandler.Json("""[{"sha":"main1234567890","commit":{"author":{"date":"2026-06-02T08:15:00Z"}}}]""");
            return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        });
        var service = new GitHubService(new HttpClient(handler));

        var activity = await service.GetLatestActivityAsync("octo", "hello", null, "main");

        Assert.Equal(string.Empty, activity.LatestReleaseTag);
        Assert.Null(activity.LatestReleaseAtUtc);
        Assert.Equal("v1.0.0", activity.LatestTag);
        Assert.Equal(DateTimeOffset.Parse("2026-03-04T05:06:07Z"), activity.LatestTagAtUtc);
        Assert.Equal("main1234567890", activity.LatestCommitSha);
        Assert.Equal(DateTimeOffset.Parse("2026-06-02T08:15:00Z"), activity.LatestCommitAtUtc);
    }

    [Fact]
    public async Task GetLatestActivityAsync_SwallowsRequestFailures()
    {
        var service = new GitHubService(new HttpClient(new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound))));

        var activity = await service.GetLatestActivityAsync("octo", "missing", null, "main");

        Assert.Equal(string.Empty, activity.LatestReleaseTag);
        Assert.Equal(string.Empty, activity.LatestTag);
        Assert.Equal(string.Empty, activity.LatestCommitSha);
        Assert.Null(activity.LatestCommitAtUtc);
    }

    [Fact]
    public async Task GetReadmeExcerptAsync_StripsMarkupAndBadges_AndReturnsNullWhenMissing()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/repos/octo/hello/readme")
            {
                return StubHttpMessageHandler.Text(
                    "# Hello\n[![Build](https://img.shields.io/badge.svg)](https://ci)\n<img src=\"logo.png\">\nUse [the docs](https://docs.example.com) to **get started** with `hello`.\n<!-- hidden -->");
            }

            return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        });
        var service = new GitHubService(new HttpClient(handler));

        var excerpt = await service.GetReadmeExcerptAsync("octo", "hello", null);

        Assert.NotNull(excerpt);
        Assert.DoesNotContain("[![Build]", excerpt);
        Assert.DoesNotContain("<img", excerpt);
        Assert.DoesNotContain("hidden", excerpt);
        Assert.DoesNotContain("```", excerpt);
        Assert.Contains("Use the docs to **get started** with `hello`.", excerpt);

        Assert.Null(await service.GetReadmeExcerptAsync("octo", "missing", null));
    }

    [Fact]
    public async Task TestTokenAsync_ReturnsLoginAndRateLimit()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = StubHttpMessageHandler.Json("""{"login":"octocat","name":"The Octocat"}""");
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "4987");
            response.Headers.TryAddWithoutValidation("x-ratelimit-limit", "5000");
            return response;
        });
        var service = new GitHubService(new HttpClient(handler));

        var account = await service.TestTokenAsync("ghp_token");

        Assert.Equal("octocat", account.Login);
        Assert.Equal("The Octocat", account.Name);
        Assert.Equal(4987, account.RateLimitRemaining);
        Assert.Equal(5000, account.RateLimitLimit);
        var request = Assert.Single(handler.RequestLog);
        Assert.Equal("https://api.github.com/user", request.Uri!.ToString());
    }

    [Fact]
    public async Task ApiErrors_AreMappedToTypedExceptions()
    {
        var notFound = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound))));
        var ex404 = await Assert.ThrowsAsync<GitHubApiException>(() => notFound.GetRepositoryAsync("octo", "missing", null));
        Assert.True(ex404.IsNotFound);
        Assert.Contains("Repository not found", ex404.Message);

        var limited = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"API rate limit exceeded for 1.2.3.4"}""", HttpStatusCode.Forbidden))));
        var ex403 = await Assert.ThrowsAsync<GitHubApiException>(() => limited.GetRepositoryAsync("octo", "hello", null));
        Assert.True(ex403.IsRateLimited);
        Assert.Contains("rate limit", ex403.Message, StringComparison.OrdinalIgnoreCase);

        var unauthorized = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"Bad credentials"}""", HttpStatusCode.Unauthorized))));
        var ex401 = await Assert.ThrowsAsync<GitHubApiException>(() => unauthorized.TestTokenAsync("bad"));
        Assert.True(ex401.IsUnauthorized);

        // A permission error is not a rate limit even when the hourly quota has remaining requests.
        var forbiddenService = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ =>
        {
            var response = StubHttpMessageHandler.Json("""{"message":"Resource not accessible by personal access token"}""", HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "4900");
            return response;
        })));
        var exForbidden = await Assert.ThrowsAsync<GitHubApiException>(() => forbiddenService.GetRepositoryAsync("octo", "hello", "ghp_token"));
        Assert.False(exForbidden.IsRateLimited);
        Assert.False(exForbidden.IsSecondaryRateLimit);
    }

    [Fact]
    public async Task SecondaryRateLimit_RetriesWithRetryAfter_ThenSucceeds()
    {
        var repoAttempts = 0;
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/repos/octo/hello/languages")
                return StubHttpMessageHandler.Json("{}");
            repoAttempts++;
            if (repoAttempts == 1)
            {
                var blocked = StubHttpMessageHandler.Json(
                    """{"message":"You have exceeded a secondary rate limit. Please wait a few minutes before you try again."}""",
                    HttpStatusCode.Forbidden);
                blocked.Headers.TryAddWithoutValidation("retry-after", "3");
                blocked.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "4990");
                blocked.Headers.TryAddWithoutValidation("x-ratelimit-limit", "5000");
                return blocked;
            }
            return StubHttpMessageHandler.Json(RepoJson);
        });
        var delays = new List<TimeSpan>();
        var service = new GitHubService(new HttpClient(handler), (delay, _) =>
        {
            delays.Add(delay);
            return Task.CompletedTask;
        });

        var info = await service.GetRepositoryAsync("octo", "hello", "ghp_token");

        Assert.Equal("octo/hello", info.FullName);
        Assert.Equal(2, repoAttempts);
        Assert.Single(delays);
        Assert.InRange(delays[0].TotalSeconds, 2.5, 3.1);
    }

    [Fact]
    public async Task PrimaryRateLimit_DoesNotRetry_AndReportsQuotaReset()
    {
        var attempts = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            attempts++;
            var response = StubHttpMessageHandler.Json(
                """{"message":"API rate limit exceeded for user ID 123."}""", HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "0");
            response.Headers.TryAddWithoutValidation("x-ratelimit-limit", "5000");
            response.Headers.TryAddWithoutValidation("x-ratelimit-reset", "1767225600");
            return response;
        });
        var delays = new List<TimeSpan>();
        var service = new GitHubService(new HttpClient(handler), (delay, _) =>
        {
            delays.Add(delay);
            return Task.CompletedTask;
        });

        var ex = await Assert.ThrowsAsync<GitHubApiException>(() => service.GetRepositoryAsync("octo", "hello", "ghp_token"));

        Assert.True(ex.IsRateLimited);
        Assert.False(ex.IsSecondaryRateLimit);
        Assert.Equal(1, attempts);
        Assert.Empty(delays);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1767225600), ex.RateLimitReset);
        var en = GitHubErrors.Describe(ex, chinese: false);
        Assert.Contains("hourly rate limit", en, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secondary", en, StringComparison.OrdinalIgnoreCase);
        var zh = GitHubErrors.Describe(ex, chinese: true);
        Assert.Contains("配额已用尽", zh);
    }

    [Fact]
    public async Task SecondaryRateLimitExhaustsRetries_FlagsSecondaryAndExplains()
    {
        var attempts = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            attempts++;
            var response = StubHttpMessageHandler.Json(
                """{"message":"You have exceeded a secondary rate limit."}""", HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "4900");
            return response;
        });
        var delays = new List<TimeSpan>();
        var service = new GitHubService(new HttpClient(handler), (delay, _) =>
        {
            delays.Add(delay);
            return Task.CompletedTask;
        });

        var ex = await Assert.ThrowsAsync<GitHubApiException>(() => service.GetRepositoryAsync("octo", "hello", "ghp_token"));

        Assert.Equal(3, attempts);
        Assert.Equal(2, delays.Count);
        Assert.InRange(delays[0].TotalSeconds, 55, 61);
        Assert.InRange(delays[1].TotalSeconds, 115, 121);
        Assert.True(ex.IsRateLimited);
        Assert.True(ex.IsSecondaryRateLimit);
        var zh = GitHubErrors.Describe(ex, chinese: true);
        Assert.Contains("次级速率限制", zh);
        var en = GitHubErrors.Describe(ex, chinese: false);
        Assert.Contains("secondary rate limit", en, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RedirectedRepository_PreservesAuthorizationAndFetchesCanonicalRepo()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/repos/octo/old")
            {
                var moved = StubHttpMessageHandler.Json("""{"message":"Moved Permanently"}""", HttpStatusCode.MovedPermanently);
                moved.Headers.Location = new Uri("https://api.github.com/repositories/123");
                return moved;
            }
            if (path == "/repositories/123")
                return StubHttpMessageHandler.Json(RepoJson);
            if (path == "/repos/octo/old/languages")
                return StubHttpMessageHandler.Json("{}");
            return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        });
        var service = new GitHubService(new HttpClient(handler));

        var info = await service.GetRepositoryAsync("octo", "old", "ghp_token");

        Assert.Equal("octo/hello", info.FullName);
        var redirected = Assert.Single(handler.RequestLog, r => r.Uri!.AbsolutePath == "/repositories/123");
        Assert.Equal("Bearer", redirected.AuthorizationScheme);
        Assert.Equal("ghp_token", redirected.AuthorizationParameter);
    }

    [Fact]
    public async Task AbuseDetection_IsTreatedAsSecondaryRateLimit()
    {
        var attempts = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            attempts++;
            var response = StubHttpMessageHandler.Json(
                """{"message":"You have triggered an abuse detection mechanism. Please wait a few minutes before you try again."}""",
                HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "3900");
            return response;
        });
        var delays = new List<TimeSpan>();
        var service = new GitHubService(new HttpClient(handler), (delay, _) =>
        {
            delays.Add(delay);
            return Task.CompletedTask;
        });

        var ex = await Assert.ThrowsAsync<GitHubApiException>(() => service.GetRepositoryAsync("octo", "hello", "ghp_token"));

        Assert.Equal(3, attempts);
        Assert.Equal(2, delays.Count);
        Assert.True(ex.IsRateLimited);
        Assert.True(ex.IsSecondaryRateLimit);
        var zh = GitHubErrors.Describe(ex, chinese: true);
        Assert.Contains("主配额仍有剩余", zh);
    }

    [Fact]
    public async Task RequestSpacing_DelaysConsecutiveRequests()
    {
        var handler = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/languages", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Json("{}")
                : StubHttpMessageHandler.Json(RepoJson));
        var delays = new List<TimeSpan>();
        var service = new GitHubService(new HttpClient(handler), (delay, _) =>
        {
            delays.Add(delay);
            return Task.CompletedTask;
        });
        service.SetRequestSpacing(TimeSpan.FromMilliseconds(250));

        await service.GetRepositoryAsync("octo", "hello", "ghp_token");

        Assert.Single(delays);
        Assert.InRange(delays[0].TotalMilliseconds, 200, 260);
    }

    [Fact]
    public async Task CancellationDuringSecondaryCooldown_ThrowsPromptly()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new StubHttpMessageHandler(_ =>
        {
            entered.TrySetResult();
            var response = StubHttpMessageHandler.Json(
                """{"message":"You have exceeded a secondary rate limit."}""", HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("retry-after", "60");
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "3900");
            return response;
        });
        var service = new GitHubService(new HttpClient(handler), (delay, ct) => Task.Delay(delay, ct));
        using var cts = new CancellationTokenSource();

        var run = service.GetRepositoryAsync("octo", "hello", "ghp_token", cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(30);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task RequestsAreSerializedAcrossConcurrentCallers()
    {
        var gate = new object();
        var active = 0;
        var maxActive = 0;
        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            lock (gate)
            {
                active++;
                if (active > maxActive)
                    maxActive = active;
            }
            try
            {
                await Task.Delay(15, ct);
            }
            finally
            {
                lock (gate)
                {
                    active--;
                }
            }

            return request.RequestUri!.AbsolutePath.EndsWith("/languages", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Json("{}")
                : StubHttpMessageHandler.Json(RepoJson);
        });
        var service = new GitHubService(new HttpClient(handler));

        var results = await Task.WhenAll(
            service.GetRepositoryAsync("octo", "hello", "ghp_token"),
            service.GetRepositoryAsync("octo", "hello", "ghp_token"));

        Assert.All(results, info => Assert.Equal("octo/hello", info.FullName));
        Assert.Equal(1, maxActive);
    }
}
