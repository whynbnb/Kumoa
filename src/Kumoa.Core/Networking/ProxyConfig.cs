using System.Net;
using Kumoa.Core.Models;

namespace Kumoa.Core.Networking;

/// <summary>Snapshot of the network proxy configuration used for every outbound request.</summary>
public sealed record ProxyOptions(string Url, bool BypassLocal)
{
    public static ProxyOptions FromSettings(SettingsModel settings)
        => new(settings.ProxyUrl ?? string.Empty, settings.ProxyBypassLocal);

    public bool IsExplicit => !string.IsNullOrWhiteSpace(Url);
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
    public static IWebProxy ResolveProxy(ProxyOptions options)
    {
        if (!options.IsExplicit)
            return HttpClient.DefaultProxy;

        if (!ProxySettingsValidator.TryNormalize(options.Url, out var normalized, out var uri) || uri is null)
            return HttpClient.DefaultProxy;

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
        var handler = new SocketsHttpHandler
        {
            Proxy = ResolveProxy(options),
            UseProxy = true,
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(90),
        };
    }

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
