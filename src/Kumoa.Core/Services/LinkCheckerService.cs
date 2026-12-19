using System.Net;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Services;

/// <summary>Outcome of checking one URL.</summary>
public sealed record LinkCheckResult(LinkHealthStatus Status, int HttpStatusCode, string Error);

/// <summary>
/// Lightweight link health checker. Sends a HEAD request first and falls back to GET when the
/// server rejects HEAD. Redirects are followed by the underlying HttpClient handler.
/// </summary>
public sealed class LinkCheckerService
{
    private const int TimeoutSeconds = 15;

    private readonly HttpClient _http;

    public LinkCheckerService(HttpClient http)
    {
        _http = http;
    }

    public async Task<LinkCheckResult> CheckAsync(string url, CancellationToken ct = default)
    {
        if (!UrlNormalizer.TryNormalize(url, out _, out var uri) || uri is null)
            return new LinkCheckResult(LinkHealthStatus.Broken, 0, "invalid-url");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));

        try
        {
            var (headStatus, headNeedsGet) = await SendAsync(HttpMethod.Head, uri, timeout.Token).ConfigureAwait(false);
            if (!headNeedsGet)
                return Classify(headStatus);

            var (getStatus, _) = await SendAsync(HttpMethod.Get, uri, timeout.Token).ConfigureAwait(false);
            return Classify(getStatus);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new LinkCheckResult(LinkHealthStatus.Broken, 0, "timeout");
        }
        catch (HttpRequestException ex)
        {
            return new LinkCheckResult(LinkHealthStatus.Broken, 0, ex.Message);
        }
        catch (IOException ex)
        {
            return new LinkCheckResult(LinkHealthStatus.Broken, 0, ex.Message);
        }
    }

    private async Task<(int StatusCode, bool NeedsGetFallback)> SendAsync(HttpMethod method, Uri uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Kumoa/1.0; +link checker)");
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        if (method == HttpMethod.Head && status is 403 or 405 or 400 or 501)
            return (status, true);
        return (status, false);
    }

    public static LinkCheckResult Classify(int statusCode) => statusCode switch
    {
        >= 200 and < 400 => new LinkCheckResult(LinkHealthStatus.Ok, statusCode, string.Empty),
        401 or 403 or 429 => new LinkCheckResult(LinkHealthStatus.Restricted, statusCode, string.Empty),
        _ => new LinkCheckResult(LinkHealthStatus.Broken, statusCode, $"HTTP {statusCode}"),
    };
}
