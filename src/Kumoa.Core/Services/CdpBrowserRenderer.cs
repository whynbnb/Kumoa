using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;

namespace Kumoa.Core.Services;

/// <summary>Renders a page in a real browser when a plain HTTP fetch is blocked or incomplete.</summary>
public interface IBrowserPageRenderer
{
    /// <summary>Stable method id recorded in page snapshots; future renderers can override it.</summary>
    string FetchMethod => PageFetchMethods.Cdp;

    Task<string?> RenderHtmlAsync(Uri uri, CancellationToken ct = default);
}

/// <summary>
/// Fallback page renderer that launches an installed Chromium-based browser in headless mode and
/// drives it through the Chrome DevTools Protocol (CDP). It waits for JavaScript-rendered content
/// and proof-of-work anti-bot challenges (such as Anubis) to finish before returning the final HTML.
/// </summary>
public sealed class CdpBrowserRenderer : IBrowserPageRenderer
{
    private const int MaxHtmlChars = 600_000;
    private const int RenderSeconds = 20;
    private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(8);
    private readonly ProxyOptions _proxy;
    private readonly SemaphoreSlim _gate = new(2, 2);

    public CdpBrowserRenderer(ProxyOptions proxy)
    {
        _proxy = proxy;
    }

    public async Task<string?> RenderHtmlAsync(Uri uri, CancellationToken ct = default)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return null;

        var executable = FindBrowserExecutable();
        if (executable is null)
            return null;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(RenderSeconds + 10));
            return await RenderCoreAsync(executable, uri, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Browser rendering is a best-effort fallback; the caller falls back to plain metadata.
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> RenderCoreAsync(string executable, Uri uri, CancellationToken token)
    {
        var profileDir = Path.Combine(Path.GetTempPath(), "kumoa-cdp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profileDir);
        Process? process = null;
        CdpConnection? connection = null;
        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in BuildArguments(profileDir))
                startInfo.ArgumentList.Add(argument);

            process = Process.Start(startInfo);
            if (process is null)
                return null;
            _ = DrainAsync(process.StandardOutput);
            _ = DrainAsync(process.StandardError);

            var wsUrl = await WaitForDebuggerAsync(process, Path.Combine(profileDir, "DevToolsActivePort"), token).ConfigureAwait(false);
            if (wsUrl is null)
                return null;

            connection = await CdpConnection.ConnectAsync(wsUrl, token).ConfigureAwait(false);
            var version = await connection.SendAsync("Browser.getVersion", null, null, token).ConfigureAwait(false);
            string? userAgent = null;
            if (version.TryGetProperty("userAgent", out var userAgentElement))
            {
                userAgent = userAgentElement.GetString();
                if (!string.IsNullOrEmpty(userAgent))
                {
                    // Hide the HeadlessChrome marker that some sites reject.
                    userAgent = userAgent.Replace("HeadlessChrome", "Chrome", StringComparison.Ordinal);
                }
            }

            var target = await connection.SendAsync(
                "Target.createTarget", new JsonObject { ["url"] = "about:blank" }, null, token).ConfigureAwait(false);
            var targetId = target.TryGetProperty("targetId", out var targetIdElement) ? targetIdElement.GetString() : null;
            if (string.IsNullOrEmpty(targetId))
                return null;

            var attach = await connection.SendAsync(
                "Target.attachToTarget",
                new JsonObject { ["targetId"] = targetId, ["flatten"] = true },
                null,
                token).ConfigureAwait(false);
            var sessionId = attach.TryGetProperty("sessionId", out var sessionElement) ? sessionElement.GetString() : null;
            if (string.IsNullOrEmpty(sessionId))
                return null;

            await connection.SendAsync("Page.enable", null, sessionId, token).ConfigureAwait(false);
            await connection.SendAsync("Runtime.enable", null, sessionId, token).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(userAgent))
            {
                await connection.SendAsync(
                    "Emulation.setUserAgentOverride",
                    new JsonObject { ["userAgent"] = userAgent },
                    sessionId,
                    token).ConfigureAwait(false);
            }

            // Reduce trivial automation detection; the isolated temporary profile still has no
            // cookies, extensions or persisted logins.
            await connection.SendAsync(
                "Page.addScriptToEvaluateOnNewDocument",
                new JsonObject { ["source"] = "Object.defineProperty(navigator, 'webdriver', { get: () => undefined });" },
                sessionId,
                token).ConfigureAwait(false);

            await connection.SendAsync(
                "Page.navigate", new JsonObject { ["url"] = uri.AbsoluteUri }, sessionId, token).ConfigureAwait(false);

            return await WaitForRenderedHtmlAsync(connection, sessionId, token).ConfigureAwait(false);
        }
        finally
        {
            connection?.Dispose();
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(3000);
                    }
                }
                catch
                {
                    // Ignore cleanup failures.
                }
                process.Dispose();
            }

            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (Directory.Exists(profileDir))
                        Directory.Delete(profileDir, true);
                    break;
                }
                catch (IOException)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }
            }
        }
    }

    private IReadOnlyList<string> BuildArguments(string profileDir)
    {
        var args = new List<string>
        {
            "--headless=new",
            "--disable-gpu",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-extensions",
            "--disable-default-apps",
            "--disable-sync",
            "--disable-background-networking",
            "--disable-component-update",
            "--disable-blink-features=AutomationControlled",
            "--mute-audio",
            "--hide-scrollbars",
            "--use-mock-keychain",
            "--window-size=1280,960",
            "--remote-debugging-port=0",
            "--remote-allow-origins=*",
            $"--user-data-dir={profileDir}",
        };

        if (OperatingSystem.IsLinux() && Environment.UserName == "root")
            args.Add("--no-sandbox");

        if (_proxy.IsExplicit && ProxySettingsValidator.TryNormalize(_proxy.Url, out _, out var proxyUri) && proxyUri is not null)
        {
            var scheme = proxyUri.Scheme.ToLowerInvariant() switch
            {
                "https" => "https",
                "socks5" => "socks5",
                _ => "http",
            };
            args.Add($"--proxy-server={scheme}://{proxyUri.Host}:{proxyUri.Port}");
            if (_proxy.BypassLocal)
                args.Add("--proxy-bypass-list=localhost;127.0.0.1;[::1];<local>");
        }

        args.Add("about:blank");
        return args;
    }

    private static async Task<string?> WaitForDebuggerAsync(Process process, string portFile, CancellationToken token)
    {
        var deadline = DateTime.UtcNow + LaunchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            if (process.HasExited)
                return null;
            if (File.Exists(portFile))
            {
                try
                {
                    var lines = await File.ReadAllLinesAsync(portFile, token).ConfigureAwait(false);
                    if (lines.Length >= 2 &&
                        int.TryParse(lines[0].Trim(), out var port) &&
                        port is > 0 and <= 65535)
                    {
                        var path = lines[1].Trim();
                        if (path.StartsWith('/'))
                            return $"ws://127.0.0.1:{port}{path}";
                    }
                }
                catch (IOException)
                {
                    // The browser may still be writing the file.
                }
            }

            await Task.Delay(100, token).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<string?> WaitForRenderedHtmlAsync(CdpConnection connection, string sessionId, CancellationToken token)
    {
        var deadline = DateTime.UtcNow.AddSeconds(RenderSeconds);
        string? lastCandidate = null;
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(DateTime.UtcNow - started < TimeSpan.FromSeconds(1) ? 500 : 700, token).ConfigureAwait(false);

            var snapshot = await EvaluateSnapshotAsync(connection, sessionId, token).ConfigureAwait(false);
            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Html))
                continue;

            var metadata = PageMetadataService.Extract(snapshot.Html);
            if (PageMetadataService.LooksLikeChallengeHtml(snapshot.Html, metadata))
            {
                // Wait for JavaScript proof-of-work / verification pages to redirect or update.
                continue;
            }

            lastCandidate = snapshot.Html;
            if (snapshot.ReadyState == "complete" && PageMetadataService.HasUsableContent(metadata))
                return snapshot.Html;
        }

        if (lastCandidate is not null)
        {
            var metadata = PageMetadataService.Extract(lastCandidate);
            if (!PageMetadataService.LooksLikeChallengeHtml(lastCandidate, metadata) &&
                PageMetadataService.HasUsableContent(metadata))
            {
                return lastCandidate;
            }
        }

        return null;
    }

    private static async Task<RenderedSnapshot?> EvaluateSnapshotAsync(CdpConnection connection, string sessionId, CancellationToken token)
    {
        var expression = $$"""
            (() => {
              const root = document.documentElement;
              const html = root ? root.outerHTML : '';
              return JSON.stringify({
                url: location.href,
                readyState: document.readyState,
                html: html.slice(0, {{MaxHtmlChars}})
              });
            })()
            """;
        JsonElement response;
        try
        {
            response = await connection.SendAsync(
                "Runtime.evaluate",
                new JsonObject
                {
                    ["expression"] = expression,
                    ["returnByValue"] = true,
                    ["awaitPromise"] = false,
                },
                sessionId,
                token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }

        if (!response.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("value", out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var raw = value.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            var html = root.TryGetProperty("html", out var htmlElement) ? htmlElement.GetString() ?? string.Empty : string.Empty;
            var ready = root.TryGetProperty("readyState", out var readyElement) ? readyElement.GetString() ?? string.Empty : string.Empty;
            var url = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? string.Empty : string.Empty;
            return new RenderedSnapshot(html, ready, url);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FindBrowserExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("KUMOA_BROWSER_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var baseDir in new[] { "/Applications", Path.Combine(home, "Applications") })
            {
                foreach (var relative in new[]
                         {
                             "Google Chrome.app/Contents/MacOS/Google Chrome",
                             "Google Chrome Canary.app/Contents/MacOS/Google Chrome Canary",
                             "Chromium.app/Contents/MacOS/Chromium",
                             "Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                             "Brave Browser.app/Contents/MacOS/Brave Browser",
                             "Vivaldi.app/Contents/MacOS/Vivaldi",
                         })
                {
                    var path = Path.Combine(baseDir, relative);
                    if (File.Exists(path))
                        return path;
                }
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            };
            var relativePaths = new[]
            {
                @"Google\Chrome\Application\chrome.exe",
                @"Chromium\Application\chrome.exe",
                @"Microsoft\Edge\Application\msedge.exe",
                @"BraveSoftware\Brave-Browser\Application\brave.exe",
                @"Vivaldi\Application\vivaldi.exe",
            };
            foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                foreach (var relative in relativePaths)
                {
                    var path = Path.Combine(root, relative);
                    if (File.Exists(path))
                        return path;
                }
            }
        }
        else
        {
            foreach (var path in new[]
                     {
                         "/usr/bin/google-chrome",
                         "/usr/bin/google-chrome-stable",
                         "/usr/bin/chromium",
                         "/usr/bin/chromium-browser",
                         "/usr/bin/microsoft-edge",
                         "/usr/bin/brave-browser",
                         "/snap/bin/chromium",
                     })
            {
                if (File.Exists(path))
                    return path;
            }
        }

        foreach (var name in new[]
                 {
                     "google-chrome", "google-chrome-stable", "chromium", "chromium-browser",
                     "microsoft-edge", "brave-browser", "chrome", "msedge",
                 })
        {
            var found = FindOnPath(name);
            if (found is not null)
                return found;
        }

        return null;
    }

    private static string? FindOnPath(string executableName)
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable))
            return null;
        var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", string.Empty } : new[] { string.Empty };
        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory, executableName + extension);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is not null)
            {
            }
        }
        catch
        {
            // Process output is discarded.
        }
    }

    private sealed record RenderedSnapshot(string Html, string ReadyState, string Url);

    /// <summary>Minimal multiplexed Chrome DevTools Protocol client over a browser WebSocket.</summary>
    private sealed class CdpConnection : IDisposable
    {
        private readonly ClientWebSocket _socket;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Task _receiveLoop;
        private int _nextId;

        private CdpConnection(ClientWebSocket socket)
        {
            _socket = socket;
            _receiveLoop = Task.Run(ReceiveLoopAsync);
        }

        public static async Task<CdpConnection> ConnectAsync(string url, CancellationToken token)
        {
            var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.Zero;
            try
            {
                await socket.ConnectAsync(new Uri(url), token).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            return new CdpConnection(socket);
        }

        public async Task<JsonElement> SendAsync(string method, JsonObject? parameters, string? sessionId, CancellationToken token)
        {
            var id = Interlocked.Increment(ref _nextId);
            var payload = new JsonObject
            {
                ["id"] = id,
                ["method"] = method,
            };
            if (parameters is not null)
                payload["params"] = parameters;
            if (!string.IsNullOrEmpty(sessionId))
                payload["sessionId"] = sessionId;

            var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
            var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = completion;
            try
            {
                await _sendLock.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
                }
                finally
                {
                    _sendLock.Release();
                }

                using var registration = token.Register(() => completion.TrySetCanceled(token));
                return await completion.Task.ConfigureAwait(false);
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        private async Task ReceiveLoopAsync()
        {
            var buffer = new byte[16 * 1024];
            try
            {
                while (!_lifetime.IsCancellationRequested && _socket.State == WebSocketState.Open)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _lifetime.Token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                            return;
                        message.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    if (result.MessageType != WebSocketMessageType.Text)
                        continue;
                    HandleMessage(Encoding.UTF8.GetString(message.ToArray()));
                }
            }
            catch
            {
                // Connection closed or aborted.
            }
            finally
            {
                foreach (var pair in _pending)
                {
                    pair.Value.TrySetException(new IOException("Browser connection closed."));
                    _pending.TryRemove(pair.Key, out _);
                }
            }
        }

        private void HandleMessage(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (!root.TryGetProperty("id", out var idElement) ||
                    !idElement.TryGetInt32(out var id) ||
                    !_pending.TryRemove(id, out var completion))
                {
                    return;
                }

                if (root.TryGetProperty("error", out var error))
                {
                    var message = error.TryGetProperty("message", out var messageElement)
                        ? messageElement.GetString() ?? "CDP error"
                        : "CDP error";
                    completion.TrySetException(new InvalidOperationException(message));
                }
                else if (root.TryGetProperty("result", out var result))
                {
                    completion.TrySetResult(result.Clone());
                }
                else
                {
                    using var empty = JsonDocument.Parse("{}");
                    completion.TrySetResult(empty.RootElement.Clone());
                }
            }
            catch (JsonException)
            {
                // Ignore malformed event messages.
            }
        }

        public void Dispose()
        {
            _lifetime.Cancel();
            try
            {
                _socket.Abort();
            }
            catch
            {
                // Ignore.
            }
            _socket.Dispose();
            _lifetime.Dispose();
            try
            {
                _receiveLoop.Wait(500);
            }
            catch
            {
                // Ignore.
            }
        }
    }
}
