using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;

namespace Kumoa.Core.Services;

public sealed class GitHubApiException : Exception
{
    public GitHubApiException(HttpStatusCode statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode StatusCode { get; }
    public bool IsRateLimited => StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests &&
                                 (Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
                                  StatusCode == HttpStatusCode.TooManyRequests);
    public bool IsNotFound => StatusCode == HttpStatusCode.NotFound;
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
}

/// <summary>Thin GitHub REST client used to enrich repository bookmarks and validate tokens.</summary>
public sealed partial class GitHubService
{
    private const string ApiBase = "https://api.github.com";

    private readonly HttpClient _http;

    public GitHubService(HttpClient http)
    {
        _http = http;
    }

    public async Task<GitHubRepoInfo> GetRepositoryAsync(string owner, string repo, string? token, CancellationToken ct = default)
    {
        using var request = CreateRequest($"{ApiBase}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}", token, "application/vnd.github+json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw CreateException(response.StatusCode, body);

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var topics = new List<string>();
            if (root.TryGetProperty("topics", out var topicsElement) && topicsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var topic in topicsElement.EnumerateArray())
                {
                    var value = topic.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        topics.Add(value);
                }
            }

            return new GitHubRepoInfo(
                Owner: GetString(root, "owner", "login", fallback: owner),
                Name: GetString(root, "name", fallback: repo),
                FullName: GetString(root, "full_name", fallback: $"{owner}/{repo}"),
                Description: GetString(root, "description"),
                Stars: GetInt(root, "stargazers_count"),
                Forks: GetInt(root, "forks_count"),
                Language: GetString(root, "language"),
                Topics: topics,
                License: GetString(root, "license", "spdx_id") is { Length: > 0 } license && license != "NOASSERTION" ? license : string.Empty,
                Homepage: GetString(root, "homepage"),
                DefaultBranch: GetString(root, "default_branch"),
                HtmlUrl: GetString(root, "html_url", fallback: $"https://github.com/{owner}/{repo}"),
                Archived: root.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True);
        }
        catch (JsonException ex)
        {
            throw new GitHubApiException(HttpStatusCode.BadGateway, $"Unexpected GitHub response: {ex.Message}");
        }
    }

    /// <summary>Returns a cleaned README excerpt, or null when the repository has no README.</summary>
    public async Task<string?> GetReadmeExcerptAsync(string owner, string repo, string? token, int maxCharacters = 3600, CancellationToken ct = default)
    {
        using var request = CreateRequest($"{ApiBase}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/readme", token, "application/vnd.github.raw+json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var cleaned = CleanReadme(raw);
        if (cleaned.Length == 0)
            return null;
        return cleaned.Length <= maxCharacters ? cleaned : cleaned[..maxCharacters];
    }

    public async Task<GitHubAccountInfo> TestTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new GitHubApiException(HttpStatusCode.Unauthorized, "GitHub token is empty.");

        using var request = CreateRequest($"{ApiBase}/user", token, "application/vnd.github+json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw CreateException(response.StatusCode, body);

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var remaining = response.Headers.TryGetValues("x-ratelimit-remaining", out var remainingValues) &&
                            int.TryParse(remainingValues.FirstOrDefault(), out var parsedRemaining)
                ? parsedRemaining
                : (int?)null;
            var limit = response.Headers.TryGetValues("x-ratelimit-limit", out var limitValues) &&
                        int.TryParse(limitValues.FirstOrDefault(), out var parsedLimit)
                ? parsedLimit
                : (int?)null;
            return new GitHubAccountInfo(GetString(root, "login"), GetString(root, "name"), remaining, limit);
        }
        catch (JsonException ex)
        {
            throw new GitHubApiException(HttpStatusCode.BadGateway, $"Unexpected GitHub response: {ex.Message}");
        }
    }

    private static HttpRequestMessage CreateRequest(string url, string? token, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.UserAgent.ParseAdd("Kumoa/1.0 (bookmark manager)");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        return request;
    }

    private static GitHubApiException CreateException(HttpStatusCode status, string body)
    {
        var message = status switch
        {
            HttpStatusCode.Unauthorized => "GitHub token is invalid or expired.",
            HttpStatusCode.Forbidden when body.Contains("rate limit", StringComparison.OrdinalIgnoreCase) => "GitHub API rate limit exceeded. Add a token in Settings to raise the limit.",
            HttpStatusCode.Forbidden => "GitHub denied access to this resource.",
            HttpStatusCode.NotFound => "Repository not found on GitHub.",
            HttpStatusCode.TooManyRequests => "GitHub API rate limit exceeded.",
            _ => $"GitHub API request failed ({(int)status}).",
        };

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("message", out var serverMessage) &&
                serverMessage.ValueKind == JsonValueKind.String)
            {
                var detail = serverMessage.GetString();
                if (!string.IsNullOrWhiteSpace(detail))
                    message = $"{message} ({detail})";
            }
        }
        catch (JsonException)
        {
            // Keep the friendly status-based message.
        }

        return new GitHubApiException(status, message);
    }

    private static string GetString(JsonElement element, string property, string? nestedProperty = null, string fallback = "")
    {
        if (!element.TryGetProperty(property, out var value))
            return fallback;
        if (nestedProperty is not null)
        {
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(nestedProperty, out var nested) && nested.ValueKind == JsonValueKind.String)
                return nested.GetString() ?? fallback;
            return fallback;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;
    }

    private static int GetInt(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.TryGetInt32(out var result) ? result : 0;

    private static string CleanReadme(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var text = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        text = HtmlCommentRegex().Replace(text, " ");
        text = HtmlTagRegex().Replace(text, " ");
        // Drop badge-only lines, image-only lines and code fences that add noise to the prompt.
        var lines = text.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 &&
                           !line.StartsWith("[![", StringComparison.Ordinal) &&
                           !line.StartsWith("![", StringComparison.Ordinal) &&
                           !line.StartsWith("```", StringComparison.Ordinal))
            .ToList();

        text = string.Join('\n', lines);
        text = MarkdownLinkRegex().Replace(text, "$1");
        text = MarkdownImageRegex().Replace(text, " ");
        text = MultiSpaceRegex().Replace(text, " ");
        text = MultiNewlineRegex().Replace(text, "\n").Trim();
        return text.Length <= 3600 ? text : text[..3600];
    }

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")]
    private static partial Regex MarkdownImageRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\n{2,}")]
    private static partial Regex MultiNewlineRegex();
}
