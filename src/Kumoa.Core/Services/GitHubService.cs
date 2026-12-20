using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;

namespace Kumoa.Core.Services;

public sealed class GitHubApiException : Exception
{
    public GitHubApiException(HttpStatusCode statusCode, string message, bool isDmca = false) : base(message)
    {
        StatusCode = statusCode;
        IsDmca = isDmca;
    }

    public HttpStatusCode StatusCode { get; }
    public bool IsDmca { get; }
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

            var language = GetString(root, "language");
            var languages = await GetLanguagesAsync(owner, repo, token, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(language) && languages.Count > 0)
                language = languages[0].Name;

            return new GitHubRepoInfo(
                Owner: GetString(root, "owner", "login", fallback: owner),
                Name: GetString(root, "name", fallback: repo),
                FullName: GetString(root, "full_name", fallback: $"{owner}/{repo}"),
                Description: GetString(root, "description"),
                Stars: GetInt(root, "stargazers_count"),
                Forks: GetInt(root, "forks_count"),
                Language: language,
                Topics: topics,
                License: GetString(root, "license", "spdx_id") is { Length: > 0 } license && license != "NOASSERTION" ? license : string.Empty,
                Homepage: GetString(root, "homepage"),
                DefaultBranch: GetString(root, "default_branch"),
                HtmlUrl: GetString(root, "html_url", fallback: $"https://github.com/{owner}/{repo}"),
                Archived: root.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True,
                Languages: languages);
        }
        catch (JsonException ex)
        {
            throw new GitHubApiException(HttpStatusCode.BadGateway, $"Unexpected GitHub response: {ex.Message}");
        }
    }

    /// <summary>
    /// Fetches the repository language breakdown (bytes per language, sorted by bytes descending).
    /// Failures are swallowed because the breakdown is supplementary metadata.
    /// </summary>
    public async Task<IReadOnlyList<GitHubLanguageShare>> GetLanguagesAsync(
        string owner,
        string repo,
        string? token,
        CancellationToken ct = default)
    {
        var url = $"{ApiBase}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/languages";
        using var document = await TryGetJsonAsync(url, token, "application/vnd.github+json", ct).ConfigureAwait(false);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return [];

        var result = new List<GitHubLanguageShare>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Number &&
                property.Value.TryGetInt64(out var bytes) &&
                bytes > 0 &&
                !string.IsNullOrWhiteSpace(property.Name))
            {
                result.Add(new GitHubLanguageShare(property.Name, bytes));
            }
        }

        return result
            .OrderByDescending(l => l.Bytes)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Fetches best-effort activity metadata: the latest release (or latest tag when no release exists)
    /// and the latest commit on the default branch. Individual failures are ignored.
    /// </summary>
    public async Task<GitHubRepoActivity> GetLatestActivityAsync(
        string owner,
        string repo,
        string? token,
        string? defaultBranch = null,
        CancellationToken ct = default)
    {
        var repoPath = $"{ApiBase}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}";
        var releaseTag = string.Empty;
        DateTimeOffset? releaseAt = null;
        var latestTag = string.Empty;
        DateTimeOffset? latestTagAt = null;
        DateTimeOffset? commitAt = null;
        var commitSha = string.Empty;

        using (var releaseDoc = await TryGetJsonAsync($"{repoPath}/releases/latest", token, "application/vnd.github+json", ct).ConfigureAwait(false))
        {
            if (releaseDoc is not null && releaseDoc.RootElement.ValueKind == JsonValueKind.Object)
            {
                releaseTag = GetString(releaseDoc.RootElement, "tag_name");
                releaseAt = GetDate(releaseDoc.RootElement, "published_at") ?? GetDate(releaseDoc.RootElement, "created_at");
                if (string.IsNullOrWhiteSpace(releaseTag))
                {
                    releaseTag = string.Empty;
                    releaseAt = null;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(releaseTag))
        {
            using var tagsDoc = await TryGetJsonAsync($"{repoPath}/tags?per_page=1", token, "application/vnd.github+json", ct).ConfigureAwait(false);
            if (tagsDoc is not null && tagsDoc.RootElement.ValueKind == JsonValueKind.Array && tagsDoc.RootElement.GetArrayLength() > 0)
            {
                var first = tagsDoc.RootElement[0];
                latestTag = GetString(first, "name");
                var tagSha = GetString(first, "commit", "sha");
                if (!string.IsNullOrWhiteSpace(latestTag) && !string.IsNullOrWhiteSpace(tagSha))
                {
                    using var tagCommitDoc = await TryGetJsonAsync(
                        $"{repoPath}/commits/{Uri.EscapeDataString(tagSha)}", token, "application/vnd.github+json", ct).ConfigureAwait(false);
                    if (tagCommitDoc is not null && tagCommitDoc.RootElement.ValueKind == JsonValueKind.Object)
                        latestTagAt = GetCommitDate(tagCommitDoc.RootElement);
                }
            }
        }

        var commitsUrl = $"{repoPath}/commits?per_page=1";
        if (!string.IsNullOrWhiteSpace(defaultBranch))
            commitsUrl += $"&sha={Uri.EscapeDataString(defaultBranch)}";
        using (var commitsDoc = await TryGetJsonAsync(commitsUrl, token, "application/vnd.github+json", ct).ConfigureAwait(false))
        {
            if (commitsDoc is not null && commitsDoc.RootElement.ValueKind == JsonValueKind.Array && commitsDoc.RootElement.GetArrayLength() > 0)
            {
                var first = commitsDoc.RootElement[0];
                commitSha = GetString(first, "sha");
                commitAt = GetCommitDate(first);
            }
        }

        return new GitHubRepoActivity(releaseTag, releaseAt, latestTag, latestTagAt, commitAt, commitSha);
    }

    private async Task<JsonDocument?> TryGetJsonAsync(string url, string? token, string accept, CancellationToken ct)
    {
        try
        {
            using var request = CreateRequest(url, token, accept);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonDocument.Parse(body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or TimeoutException)
        {
            return null;
        }
    }

    private static DateTimeOffset? GetDate(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        return DateTimeOffset.TryParse(
            value.GetString(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset? GetCommitDate(JsonElement element)
    {
        if (!element.TryGetProperty("commit", out var commit) || commit.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var role in new[] { "committer", "author" })
        {
            if (commit.TryGetProperty(role, out var person) &&
                person.ValueKind == JsonValueKind.Object &&
                GetDate(person, "date") is { } date)
            {
                return date;
            }
        }
        return null;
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

        var isDmca = false;
        var hasBlockReason = false;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("message", out var serverMessage) &&
                serverMessage.ValueKind == JsonValueKind.String)
            {
                var detail = serverMessage.GetString();
                if (!string.IsNullOrWhiteSpace(detail))
                    message = $"{message} ({detail})";
            }
            if (root.TryGetProperty("block", out var block) &&
                block.ValueKind == JsonValueKind.Object &&
                block.TryGetProperty("reason", out var reasonElement) &&
                reasonElement.ValueKind == JsonValueKind.String)
            {
                var reason = reasonElement.GetString();
                if (!string.IsNullOrWhiteSpace(reason))
                {
                    hasBlockReason = true;
                    isDmca = string.Equals(reason, "dmca", StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        catch (JsonException)
        {
            // Keep the friendly status-based message.
        }

        if (status == (HttpStatusCode)451 && !hasBlockReason &&
            (body.Contains("dmca", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("Repository access blocked", StringComparison.OrdinalIgnoreCase)))
        {
            isDmca = true;
        }

        return new GitHubApiException(status, message, isDmca);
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
