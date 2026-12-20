using System.Net;
using Kumoa.Core.Models;

namespace Kumoa.Core.Networking;

/// <summary>Routing priority values used when the proxy master switch is enabled.</summary>
public static class ProxyPriorities
{
    /// <summary>Always use the proxy; fail without falling back to a direct connection.</summary>
    public const string Always = "always";

    /// <summary>Try the proxy first and fall back to a direct connection on failure.</summary>
    public const string PreferProxy = "prefer-proxy";

    /// <summary>Try a direct connection first and fall back to the proxy on failure.</summary>
    public const string PreferDirect = "prefer-direct";

    public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        Always => Always,
        PreferDirect => PreferDirect,
        PreferProxy => PreferProxy,
        _ => PreferProxy,
    };
}

/// <summary>Snapshot of the network proxy configuration used for every outbound request.</summary>
public sealed record ProxyOptions(
    string Url,
    bool BypassLocal,
    bool Enabled = true,
    string Priority = ProxyPriorities.PreferProxy)
{
    public static ProxyOptions FromSettings(SettingsModel settings)
        => new(
            settings.ProxyUrl ?? string.Empty,
            settings.ProxyBypassLocal,
            settings.ProxyEnabled,
            ProxyPriorities.Normalize(settings.ProxyPriority));

    public bool IsExplicit => Enabled && !string.IsNullOrWhiteSpace(Url);

    public string NormalizedPriority => ProxyPriorities.Normalize(Priority);
}

public static class ProxySettingsValidator
{
    /// <summary>
    /// Validates and normalizes a proxy URL. Supported schemes: http, https, socks5 and socks5h
    /// (socks5h is treated as socks5 because .NET resolves host names through the SOCKS5 proxy).
    /// Credentials may be embedded as scheme://user:password@host:port.
    /// </summary>
    public static bool TryNormalize(string? raw, out string normalized, out Uri? uri)
    {
        normalized = string.Empty;
        uri = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var candidate = raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) || string.IsNullOrWhiteSpace(parsed.Host))
            return false;

        string scheme;
        int defaultPort;
        switch (parsed.Scheme.ToLowerInvariant())
        {
            case "http":
                scheme = Uri.UriSchemeHttp;
                defaultPort = 80;
                break;
            case "https":
                scheme = Uri.UriSchemeHttps;
                defaultPort = 443;
                break;
            case "socks5":
            case "socks5h":
            case "socks":
                scheme = "socks5";
                defaultPort = 1080;
                break;
            default:
                return false;
        }

        var port = parsed.Port > 0 ? parsed.Port : defaultPort;
        if (port is < 1 or > 65535)
            return false;

        var builder = new UriBuilder
        {
            Scheme = scheme,
            Host = parsed.Host,
            Port = port,
            Path = string.Empty,
            Query = string.Empty,
            Fragment = string.Empty,
        };

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            var separator = parsed.UserInfo.IndexOf(':');
            if (separator >= 0)
            {
                builder.UserName = Uri.UnescapeDataString(parsed.UserInfo[..separator]);
                builder.Password = Uri.UnescapeDataString(parsed.UserInfo[(separator + 1)..]);
            }
            else
            {
                builder.UserName = Uri.UnescapeDataString(parsed.UserInfo);
            }
        }

        uri = builder.Uri;
        normalized = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.UserInfo, UriFormat.UriEscaped);
        // Keep a clean, readable URL (no trailing slash) while preserving credentials.
        if (normalized.EndsWith('/'))
            normalized = normalized.TrimEnd('/');
        return true;
    }
}

/// <summary>Creates proxy-aware HttpClients and routes local/LAN targets around an explicit proxy.</summary>
public static class ProxyHttpClientFactory
{
    /// <summary>
    /// Resolves the explicit proxy, or <c>null</c> when the master switch is off or the URL is
    /// missing/invalid. A <c>null</c> proxy means requests connect directly without system or
    /// environment proxies.
    /// </summary>
    public static IWebProxy? ResolveProxy(ProxyOptions options)
    {
        if (!options.IsExplicit)
            return null;

        if (!ProxySettingsValidator.TryNormalize(options.Url, out _, out var uri) || uri is null)
            return null;

        // WebProxy wants the endpoint only; credentials are supplied separately.
        var endpoint = new Uri(uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped));
        var proxy = new WebProxy(endpoint);
        var userInfo = uri.UserInfo;
        if (!string.IsNullOrEmpty(userInfo))
        {
            var separator = userInfo.IndexOf(':');
            var userName = Uri.UnescapeDataString(separator >= 0 ? userInfo[..separator] : userInfo);
            var password = separator >= 0 ? Uri.UnescapeDataString(userInfo[(separator + 1)..]) : string.Empty;
            proxy.Credentials = new NetworkCredential(userName, password);
        }

        return options.BypassLocal ? new BypassLocalWebProxy(proxy) : proxy;
    }

    public static HttpClient CreateHttpClient(ProxyOptions options, TimeSpan? timeout = null, bool allowAutoRedirect = true)
    {
        var proxy = ResolveProxy(options);
        HttpMessageHandler handler;

        if (proxy is null || options.NormalizedPriority == ProxyPriorities.Always)
        {
            handler = CreateSocketsHandler(proxy, allowAutoRedirect);
        }
        else
        {
            var proxyFirst = options.NormalizedPriority == ProxyPriorities.PreferProxy;
            var proxyHandler = CreateSocketsHandler(proxy, allowAutoRedirect);
            var directHandler = CreateSocketsHandler(null, allowAutoRedirect);
            handler = proxyFirst
                ? new ProxyFailoverHandler(proxyHandler, directHandler)
                : new ProxyFailoverHandler(directHandler, proxyHandler);
        }

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(90),
        };
    }

    private static SocketsHttpHandler CreateSocketsHandler(IWebProxy? proxy, bool allowAutoRedirect)
        => new()
        {
            Proxy = proxy,
            UseProxy = proxy is not null,
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

    public static bool IsLocalOrPrivateHost(string host)
    {
        var value = host.Trim().Trim('[', ']').ToLowerInvariant();
        if (value is "localhost" or "localhost.localdomain" ||
            value.EndsWith(".localhost", StringComparison.Ordinal) ||
            value.EndsWith(".local", StringComparison.Ordinal))
            return true;

        if (!IPAddress.TryParse(value, out var address))
            return false;

        if (IPAddress.IsLoopback(address))
            return true;

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10 ||
                   (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 169 && bytes[1] == 254) ||
                   (bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal)
                return true;
            // IPv4-mapped IPv6 addresses (::ffff:192.168.x.x).
            if (address.IsIPv4MappedToIPv6)
                return IsLocalOrPrivateHost(address.MapToIPv4().ToString());
        }

        return false;
    }
}

/// <summary>
/// Tries a primary handler (for example proxy) and transparently replays the request through a
/// fallback handler (for example direct) on connection failures or proxy-level error statuses.
/// </summary>
internal sealed class ProxyFailoverHandler : HttpMessageHandler
{
    private readonly HttpMessageInvoker _primary;
    private readonly HttpMessageInvoker _fallback;

    public ProxyFailoverHandler(HttpMessageHandler primary, HttpMessageHandler fallback)
    {
        _primary = new HttpMessageInvoker(primary, disposeHandler: true);
        _fallback = new HttpMessageInvoker(fallback, disposeHandler: true);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var snapshot = await RequestSnapshot.CreateAsync(request, cancellationToken).ConfigureAwait(false);

        var fallback = false;
        try
        {
            using var primaryRequest = snapshot.CreateRequest();
            var response = await _primary.SendAsync(primaryRequest, cancellationToken).ConfigureAwait(false);
            if (!IsProxyFailureStatus(response.StatusCode))
                return response;
            response.Dispose();
            fallback = true;
        }
        catch (Exception ex) when (ShouldFallback(ex, cancellationToken))
        {
            fallback = true;
        }

        if (!fallback)
            throw new InvalidOperationException("Proxy failover reached an invalid state.");

        using var fallbackRequest = snapshot.CreateRequest();
        return await _fallback.SendAsync(fallbackRequest, cancellationToken).ConfigureAwait(false);
    }

    private static bool ShouldFallback(Exception exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return false;
        return exception is HttpRequestException or IOException or OperationCanceledException;
    }

    private static bool IsProxyFailureStatus(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.ProxyAuthenticationRequired
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _primary.Dispose();
            _fallback.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class RequestSnapshot
    {
        private HttpMethod Method { get; init; } = HttpMethod.Get;
        private Uri? RequestUri { get; init; }
        private Version Version { get; init; } = HttpVersion.Version11;
        private HttpVersionPolicy VersionPolicy { get; init; }
        private List<KeyValuePair<string, IEnumerable<string>>> Headers { get; init; } = [];
        private List<KeyValuePair<string, IEnumerable<string>>> ContentHeaders { get; init; } = [];
        private byte[]? ContentBytes { get; init; }
        private List<KeyValuePair<string, object?>> Options { get; init; } = [];

        public static async Task<RequestSnapshot> CreateAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[]? contentBytes = null;
            var contentHeaders = new List<KeyValuePair<string, IEnumerable<string>>>();
            if (request.Content is not null)
            {
                contentBytes = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                foreach (var header in request.Content.Headers)
                {
                    if (string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                        continue;
                    contentHeaders.Add(new KeyValuePair<string, IEnumerable<string>>(header.Key, header.Value.ToArray()));
                }
            }

            var headers = request.Headers
                .Select(header => new KeyValuePair<string, IEnumerable<string>>(header.Key, header.Value.ToArray()))
                .ToList();
            var options = request.Options.Select(option => new KeyValuePair<string, object?>(option.Key, option.Value)).ToList();

            return new RequestSnapshot
            {
                Method = request.Method,
                RequestUri = request.RequestUri,
                Version = request.Version,
                VersionPolicy = request.VersionPolicy,
                Headers = headers,
                ContentHeaders = contentHeaders,
                ContentBytes = contentBytes,
                Options = options,
            };
        }

        public HttpRequestMessage CreateRequest()
        {
            var request = new HttpRequestMessage(Method, RequestUri)
            {
                Version = Version,
                VersionPolicy = VersionPolicy,
            };
            foreach (var header in Headers)
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (ContentBytes is not null)
            {
                var content = new ByteArrayContent(ContentBytes);
                foreach (var header in ContentHeaders)
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                request.Content = content;
            }
            foreach (var option in Options)
                request.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
            return request;
        }
    }
}

/// <summary>Wraps a proxy and bypasses it for localhost and private LAN destinations.</summary>
public sealed class BypassLocalWebProxy : IWebProxy
{
    private readonly IWebProxy _inner;

    public BypassLocalWebProxy(IWebProxy inner)
    {
        _inner = inner;
    }

    public ICredentials? Credentials
    {
        get => _inner.Credentials;
        set => _inner.Credentials = value;
    }

    public Uri? GetProxy(Uri destination)
        => destination is not null && ProxyHttpClientFactory.IsLocalOrPrivateHost(destination.Host)
            ? destination
            : _inner.GetProxy(destination!);

    public bool IsBypassed(Uri host)
        => host is null || ProxyHttpClientFactory.IsLocalOrPrivateHost(host.Host) || _inner.IsBypassed(host);
}
