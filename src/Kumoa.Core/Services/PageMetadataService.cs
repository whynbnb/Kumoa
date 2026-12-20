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

    private readonly HttpClient _http;

    public PageMetadataService(HttpClient http)
    {
        _http = http;
    }

    public async Task<PageMetadata?> FetchAsync(Uri uri, CancellationToken ct = default)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return null;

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
                return null;

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (mediaType.Length > 0 &&
                !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase))
                return null;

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
                return null;

            var html = Decode(buffer.AsSpan(0, total), response.Content.Headers.ContentType?.CharSet);
            return Extract(html);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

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
