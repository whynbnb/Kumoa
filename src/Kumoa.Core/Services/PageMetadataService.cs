using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;

namespace Kumoa.Core.Services;

/// <summary>
/// Fetches lightweight public page metadata (title, description, visible text excerpt)
/// so the LLM can summarise links whose bookmark title alone is not informative.
/// </summary>
public sealed partial class PageMetadataService
{
    private const int MaxBytes = 262_144;

    private static readonly string[] ChallengeHtmlMarkers =
    [
        "anubis_challenge", "anubis_version", "/.within.website/",
        "cf-chl", "challenge-platform", "cf-turnstile", "cf_chl_opt", "__cf_chl",
        "ddos-guard", "check.ddos-guard.net", "_incapsula_resource", "incapsula incident",
        "captcha-delivery.com", "px-captcha", "perimeterx", "arkoselabs", "funcaptcha",
        "checking your browser before accessing", "enable javascript and cookies to continue",
        "checking if the site connection is secure", "please verify you are a human",
    ];

    private static readonly string[] ChallengeTitleMarkers =
    [
        "making sure you're not a bot", "just a moment", "checking your browser",
        "attention required", "security checkpoint", "access denied", "ddos-guard",
        "human verification", "verify you are human", "are you a robot", "bot verification",
    ];

    private static readonly string[] ChallengeTextMarkers =
    [
        "making sure you're not a bot", "checking your browser", "verify you are human",
        "verifying you are human", "human verification", "security checkpoint",
        "enable javascript and cookies to continue", "please enable javascript",
        "please turn javascript on", "checking if the site connection is secure",
        "performing security verification", "are you a robot", "bot verification",
        "sucuri website firewall", "incapsula incident",
    ];

    private readonly HttpClient _http;
    private readonly IBrowserPageRenderer? _browserRenderer;

    public PageMetadataService(HttpClient http, IBrowserPageRenderer? browserRenderer = null)
    {
        _http = http;
        _browserRenderer = browserRenderer;
    }

    public async Task<PageMetadata?> FetchAsync(Uri uri, CancellationToken ct = default, bool allowBrowserFallback = false)
    {
        var direct = await FetchDirectAsync(uri, ct).ConfigureAwait(false);
        if (direct.Metadata is not null && !direct.IsChallenge && HasUsableContent(direct.Metadata))
            return direct.Metadata with { FetchMethod = PageFetchMethods.Http };

        if (allowBrowserFallback && direct.CanFallback && _browserRenderer is not null)
        {
            string? renderedHtml = null;
            try
            {
                renderedHtml = await _browserRenderer.RenderHtmlAsync(uri, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Browser fallback is best-effort.
            }

            if (!string.IsNullOrWhiteSpace(renderedHtml))
            {
                var rendered = Extract(renderedHtml);
                if (!LooksLikeChallengeHtml(renderedHtml, rendered) && HasUsableContent(rendered))
                {
                    return rendered with
                    {
                        FetchMethod = PageFetchMethods.Normalize(_browserRenderer.FetchMethod),
                    };
                }
            }
        }

        // Never hand an anti-bot / verification page to the LLM as if it were the site content.
        if (direct.Metadata is not null && !direct.IsChallenge)
            return direct.Metadata with { FetchMethod = PageFetchMethods.Http };
        return null;
    }

    private async Task<DirectFetchResult> FetchDirectAsync(Uri uri, CancellationToken ct)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return new DirectFetchResult(null, IsChallenge: false, CanFallback: false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Kumoa/1.0; +bookmark metadata reader)");
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");
            var sendTask = _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            HttpResponseMessage response;
            try
            {
                response = await sendTask.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.Token.IsCancellationRequested)
            {
                _ = sendTask.ContinueWith(
                    completed =>
                    {
                        if (completed.IsCompletedSuccessfully)
                            completed.Result.Dispose();
                        _ = completed.Exception;
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                throw;
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    var canFallback = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable ||
                                      (int)response.StatusCode >= 500;
                    return new DirectFetchResult(null, IsChallenge: false, CanFallback: canFallback);
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (mediaType.Length > 0 &&
                    !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                    !mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase))
                    return new DirectFetchResult(null, IsChallenge: false, CanFallback: false);

                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                var buffer = new byte[MaxBytes];
                var total = 0;
                while (total < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), timeout.Token).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    total += read;
                }

                if (total == 0)
                    return new DirectFetchResult(null, IsChallenge: false, CanFallback: true);

                var html = Decode(buffer.AsSpan(0, total), response.Content.Headers.ContentType?.CharSet);
                var metadata = Extract(html);
                var isChallenge = LooksLikeChallengeHtml(html, metadata);
                var needsRender = isChallenge || !HasUsableContent(metadata);
                return new DirectFetchResult(metadata, isChallenge, needsRender);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Plain fetch timed out; a browser may still finish loading the page.
            return new DirectFetchResult(null, IsChallenge: false, CanFallback: true);
        }
        catch (HttpRequestException)
        {
            return new DirectFetchResult(null, IsChallenge: false, CanFallback: false);
        }
        catch (IOException)
        {
            return new DirectFetchResult(null, IsChallenge: false, CanFallback: true);
        }
    }

    /// <summary>Returns true when the HTML looks like an anti-bot, proof-of-work or JS verification page.</summary>
    public static bool LooksLikeChallengeHtml(string html, PageMetadata? metadata = null)
    {
        if (string.IsNullOrWhiteSpace(html))
            return false;

        var sample = html.Length > 150_000 ? html[..150_000] : html;
        var lower = sample.ToLowerInvariant();
        foreach (var marker in ChallengeHtmlMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
                return true;
        }

        var meta = metadata ?? Extract(html);
        if (meta.Excerpt.Length >= 800)
            return false;

        var title = meta.Title.ToLowerInvariant();
        foreach (var marker in ChallengeTitleMarkers)
        {
            if (title.Contains(marker, StringComparison.Ordinal))
                return true;
        }

        if (meta.Excerpt.Length < 600)
        {
            var excerpt = meta.Excerpt.Length > 800 ? meta.Excerpt[..800] : meta.Excerpt;
            var text = $"{meta.Title} {meta.Description} {excerpt}".ToLowerInvariant();
            foreach (var marker in ChallengeTextMarkers)
            {
                if (text.Contains(marker, StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    /// <summary>Returns true when extracted metadata contains enough signal to describe the page.</summary>
    public static bool HasUsableContent(PageMetadata metadata)
    {
        var signal = (metadata.Title?.Trim().Length ?? 0) +
                     (metadata.Description?.Trim().Length ?? 0) +
                     (metadata.Excerpt?.Trim().Length ?? 0);
        return signal >= 20;
    }

    private sealed record DirectFetchResult(PageMetadata? Metadata, bool IsChallenge, bool CanFallback);

    private static string Decode(ReadOnlySpan<byte> bytes, string? headerCharset)
    {
        var charset = headerCharset;
        if (string.IsNullOrWhiteSpace(charset))
        {
            var prefix = Encoding.ASCII.GetString(bytes[..Math.Min(bytes.Length, 4096)]);
            var match = MetaCharsetRegex().Match(prefix);
            if (match.Success)
                charset = match.Groups["cs"].Value;
        }

        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim('"', '\'', ' ')).GetString(bytes);
            }
            catch (ArgumentException)
            {
                // Unknown charset, fall back to UTF-8.
            }
        }

        return Encoding.UTF8.GetString(bytes);
    }

    public static PageMetadata Extract(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return new PageMetadata(string.Empty, string.Empty, string.Empty, string.Empty);

        var title = string.Empty;
        var description = string.Empty;
        var siteName = string.Empty;
        var ogTitle = string.Empty;

        var titleMatch = TitleRegex().Match(html);
        if (titleMatch.Success)
            title = CleanText(titleMatch.Groups["title"].Value);

        foreach (Match meta in MetaTagRegex().Matches(html))
        {
            var attributes = ParseAttributes(meta.Groups["attrs"].Value);
            var key = attributes.GetValueOrDefault("name") ?? attributes.GetValueOrDefault("property") ?? attributes.GetValueOrDefault("itemprop");
            var content = attributes.GetValueOrDefault("content");
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content))
                continue;

            content = CleanText(content);
            switch (key.ToLowerInvariant())
            {
                case "description":
                    if (description.Length == 0)
                        description = content;
                    break;
                case "og:description":
                case "twitter:description":
                    description = content;
                    break;
                case "og:site_name":
                    siteName = content;
                    break;
                case "og:title":
                    ogTitle = content;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(title))
            title = ogTitle;
        if (string.IsNullOrWhiteSpace(title))
        {
            var h1 = H1Regex().Match(html);
            if (h1.Success)
                title = CleanText(h1.Groups["h1"].Value);
        }

        var body = html;
        body = ScriptStyleRegex().Replace(body, " ");
        body = CommentRegex().Replace(body, " ");
        body = TagRegex().Replace(body, " ");
        var text = CleanText(body);
        if (description.Length > 700)
            description = description[..700].TrimEnd() + "…";
        if (text.Length > 1400)
            text = text[..1400].TrimEnd() + "…";

        var readableContent = ExtractReadableContent(html);
        return new PageMetadata(title, description, siteName, text, readableContent);
    }

    /// <summary>Extracts readable article text (preferring &lt;article&gt;/&lt;main&gt;) for offline reading.</summary>
    private static string ExtractReadableContent(string html)
    {
        const int maxChars = 20_000;
        var candidate = html;

        var article = ArticleRegex().Match(html);
        if (article.Success && article.Groups["body"].Value.Length > 24)
        {
            candidate = article.Groups["body"].Value;
        }
        else
        {
            var main = MainRegex().Match(html);
            if (main.Success && main.Groups["body"].Value.Length > 24)
                candidate = main.Groups["body"].Value;
        }

        candidate = ScriptStyleRegex().Replace(candidate, " ");
        candidate = CommentRegex().Replace(candidate, " ");
        candidate = BlockBreakRegex().Replace(candidate, "\n");
        candidate = TagRegex().Replace(candidate, " ");

        var lines = new List<string>();
        foreach (var rawLine in WebUtility.HtmlDecode(candidate).Split('\n'))
        {
            var line = WhitespaceRegex().Replace(rawLine, " ").Trim();
            if (line.Length > 0)
                lines.Add(line);
        }

        var content = string.Join("\n", lines);
        if (content.Length > maxChars)
            content = content[..maxChars].TrimEnd() + "…";
        return content;
    }

    private static Dictionary<string, string> ParseAttributes(string attributes)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributeRegex().Matches(attributes))
        {
            var name = match.Groups["name"].Value;
            var value = match.Groups["dq"].Success
                ? match.Groups["dq"].Value
                : match.Groups["sq"].Success
                    ? match.Groups["sq"].Value
                    : match.Groups["bare"].Value;
            result[name] = WebUtility.HtmlDecode(value);
        }

        return result;
    }

    private static string CleanText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        var decoded = WebUtility.HtmlDecode(raw);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    [GeneratedRegex(@"charset\s*=\s*[""']?\s*(?<cs>[A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MetaCharsetRegex();

    [GeneratedRegex(@"<title[^>]*>(?<title>.*?)</title\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<h1[^>]*>(?<h1>.*?)</h1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex H1Regex();

    [GeneratedRegex(@"<meta\s+(?<attrs>[^>]*?)/?>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex MetaTagRegex();

    [GeneratedRegex(@"(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<bare>[^\s>]+))", RegexOptions.Compiled, 1000)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"<(script|style|noscript|template|svg)[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline, 1000)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline, 1000)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"<article\b[^>]*>(?<body>.*?)</article\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex ArticleRegex();

    [GeneratedRegex(@"<main\b[^>]*>(?<body>.*?)</main\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex MainRegex();

    [GeneratedRegex(@"</?(p|div|br|hr|li|ul|ol|h[1-6]|section|article|main|tr|table|blockquote|pre|header|footer)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreakRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();
}
