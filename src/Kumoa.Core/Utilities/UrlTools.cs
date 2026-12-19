using System.Text.RegularExpressions;

namespace Kumoa.Core.Utilities;

public static partial class UrlNormalizer
{
    /// <summary>
    /// Normalizes an HTTP(S) URL for de-duplication: lower-case host, no fragment,
    /// no default port and no trailing slash on an empty path.
    /// </summary>
    public static bool TryNormalize(string? raw, out string normalized, out Uri? uri)
    {
        normalized = string.Empty;
        uri = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var candidate = raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed))
            return false;

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            return false;

        if (string.IsNullOrWhiteSpace(parsed.Host))
            return false;

        var builder = new UriBuilder(parsed)
        {
            Fragment = string.Empty,
            Host = parsed.Host.ToLowerInvariant(),
        };
        if (parsed.IsDefaultPort)
            builder.Port = -1;

        var result = builder.Uri.GetComponents(
            UriComponents.SchemeAndServer | UriComponents.PathAndQuery,
            UriFormat.UriEscaped);

        // Drop a lone trailing slash on the root path, keep meaningful trailing slashes elsewhere
        // but also treat "/docs/" and "/docs" as the same page.
        var queryIndex = result.IndexOf('?');
        var pathPart = queryIndex >= 0 ? result[..queryIndex] : result;
        var queryPart = queryIndex >= 0 ? result[queryIndex..] : string.Empty;
        var schemeEnd = pathPart.IndexOf("://", StringComparison.Ordinal) + 3;
        var pathStart = pathPart.IndexOf('/', schemeEnd);
        if (pathStart >= 0)
        {
            var path = pathPart[pathStart..];
            path = path.TrimEnd('/');
            if (path.Length == 0)
                path = "/";
            pathPart = pathPart[..pathStart] + (path == "/" && queryPart.Length == 0 ? string.Empty : path);
        }

        normalized = pathPart + queryPart;
        uri = builder.Uri;
        return true;
    }

    public static string GetDomain(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var host = uri.Host.ToLowerInvariant();
            return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        }

        return string.Empty;
    }

    public static string GetDisplayUrl(string url, int maxLength = 82)
    {
        if (string.IsNullOrWhiteSpace(url))
            return string.Empty;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return Shorten(url, maxLength);

        var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        var rest = uri.PathAndQuery == "/" ? string.Empty : uri.PathAndQuery;
        return Shorten(host + rest, maxLength);
    }

    private static string Shorten(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..Math.Max(0, maxLength - 1)] + "…";
}

public static partial class GitHubUrl
{
    private static readonly HashSet<string> ReservedOwners = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "account", "apps", "blog", "business", "codespaces", "collections", "contact",
        "customer-stories", "dashboard", "discussions", "enterprise", "events", "explore",
        "features", "gist", "git-guards", "home", "issues", "join", "login", "logout",
        "marketplace", "new", "notifications", "open-source", "organizations", "orgs",
        "packages", "pricing", "pulls", "readme", "search", "security", "settings",
        "signup", "sitemap", "sponsors", "stars", "team", "topics", "trending", "users",
        "watching", "why-github",
    };

    public static bool IsGitHubHost(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        return host is "github.com" or "www.github.com";
    }

    /// <summary>
    /// Extracts owner/repository from github.com URLs. Deeper links such as /issues/12
    /// resolve to their parent repository; non-repository pages return false.
    /// </summary>
    public static bool TryParseRepo(string? url, out string owner, out string repo)
    {
        owner = string.Empty;
        repo = string.Empty;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;

        if (!IsGitHubHost(uri))
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
            return false;

        var candidateOwner = Uri.UnescapeDataString(segments[0]);
        var candidateRepo = Uri.UnescapeDataString(segments[1]);
        if (candidateRepo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            candidateRepo = candidateRepo[..^4];

        if (ReservedOwners.Contains(candidateOwner))
            return false;

        if (!OwnerRegex().IsMatch(candidateOwner) || !RepoRegex().IsMatch(candidateRepo))
            return false;

        owner = candidateOwner;
        repo = candidateRepo;
        return true;
    }

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$", RegexOptions.CultureInvariant)]
    private static partial Regex OwnerRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex RepoRegex();
}
