using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Services;

public sealed class GitHubApiException : Exception
{
    public GitHubApiException(
        HttpStatusCode statusCode,
        string message,
        bool isDmca = false,
        bool isRateLimited = false,
        bool isSecondaryRateLimit = false,
        DateTimeOffset? rateLimitReset = null,
        TimeSpan? retryAfter = null) : base(message)
    {
        StatusCode = statusCode;
        IsDmca = isDmca;
        IsRateLimited = isRateLimited;
        IsSecondaryRateLimit = isSecondaryRateLimit;
        RateLimitReset = rateLimitReset;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode StatusCode { get; }
    public bool IsDmca { get; }
    public bool IsRateLimited { get; }
    /// <summary>
    /// True when GitHub's abuse/secondary limit (short bursts or concurrent requests) was hit.
    /// The primary hourly quota can still show thousands of remaining requests in this case.
    /// </summary>
    public bool IsSecondaryRateLimit { get; }
    public DateTimeOffset? RateLimitReset { get; }
    public TimeSpan? RetryAfter { get; }
    public bool IsNotFound => StatusCode == HttpStatusCode.NotFound;
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
}

/// <summary>Thin GitHub REST client used to enrich repository bookmarks and validate tokens.</summary>
public sealed partial class GitHubService
{
    private const string ApiBase = "https://api.github.com";
    private const int MaxRateLimitRetries = 2;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan DefaultSecondaryCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan MaxRequestSpacing = TimeSpan.FromSeconds(2);

    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    // GitHub recommends serial requests per token; the default limit is 1, and users can raise it
    // in Settings. Request bursts above the limit are queued instead of hitting secondary limits.
    private readonly AsyncConcurrencyGate _requestGate = new(1);
    private readonly AsyncConcurrencyGate _pacingGate = new(1);
    private readonly object _cooldownSync = new();
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;
    private long _cooldownVersion;
    private TimeSpan _requestSpacing = TimeSpan.Zero;
    private DateTimeOffset _lastRequestStartedAt = DateTimeOffset.MinValue;

    public GitHubService(HttpClient http, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Sets the maximum number of concurrent GitHub API requests (clamped to 1–8).</summary>
    public void SetConcurrency(int concurrency) => _requestGate.SetLimit(Math.Clamp(concurrency, 1, 8));

    /// <summary>Minimum delay between request starts; prevents triggering GitHub secondary rate limits.</summary>
    public void SetRequestSpacing(TimeSpan spacing) => _requestSpacing = spacing < TimeSpan.Zero ? TimeSpan.Zero : spacing;

    private sealed record GitHubResponse(
        HttpStatusCode StatusCode,
        string Body,
        int? RateLimitRemaining,
        int? RateLimitLimit,
        DateTimeOffset? RateLimitReset,
        TimeSpan? RetryAfter)
    {
        public bool IsSuccess => (int)StatusCode is >= 200 and < 300;
    }

    /// <summary>
    /// Sends GitHub API requests through the configured concurrency gate with request pacing,
    /// captures headers and body, and handles secondary rate limits (403/429) by setting a shared
    /// cooldown (default 60s, honoring <c>retry-after</c>) before retrying. Primary hourly quota
    /// exhaustion (remaining = 0) is never retried.
    /// </summary>
    private async Task<GitHubResponse> SendAsync(string url, string? token, string accept, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await WaitForCooldownAsync(ct).ConfigureAwait(false);
            GitHubResponse result;
            await _requestGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await PaceAsync(ct).ConfigureAwait(false);
                result = await SendFollowingRedirectsAsync(url, token, accept, ct).ConfigureAwait(false);
            }
            finally
            {
                _requestGate.Release();
            }

            var delay = GetRetryDelay(result, attempt);
            if (delay is null)
                return result;

            // Apply the cooldown to all GitHub requests, not just this one, so a burst cannot keep
            // hammering the API and cascading into failures.
            StartCooldown(delay.Value);
            IncreaseSpacing();
            if (attempt >= MaxRateLimitRetries)
                return result;
            // The next loop iteration waits for the shared cooldown before retrying.
        }
    }

    /// <summary>
    /// Follows GitHub API redirects (for example renamed/transferred repositories redirect to
    /// <c>/repositories/{id}</c>) manually so the Authorization header is preserved for same-host
    /// redirects. Automatic redirect handling in HttpClient drops Authorization and silently turns
    /// authenticated requests into anonymous ones.
    /// </summary>
    private async Task<GitHubResponse> SendFollowingRedirectsAsync(string url, string? token, string accept, CancellationToken ct)
    {
        var currentUrl = url;
        var effectiveToken = token;
        for (var redirect = 0; ; redirect++)
        {
            using var request = CreateRequest(currentUrl, effectiveToken, accept);
            using var response = await SendRequestAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 &&
                redirect < MaxRedirects &&
                response.Headers.Location is { } location)
            {
                var currentUri = new Uri(currentUrl);
                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                var sameOrigin = string.Equals(currentUri.Scheme, nextUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(currentUri.Host, nextUri.Host, StringComparison.OrdinalIgnoreCase);
                currentUrl = nextUri.ToString();
                if (!sameOrigin)
                    effectiveToken = null;
                continue;
            }

            return ToResponse(response, body);
        }
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var sendTask = _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        try
        {
            return await sendTask.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Make sure a late response is disposed and any fault is observed.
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
    }

    private async Task PaceAsync(CancellationToken ct)
    {
        var spacing = _requestSpacing;
        if (spacing <= TimeSpan.Zero)
            return;

        await _pacingGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = spacing - (DateTimeOffset.UtcNow - _lastRequestStartedAt);
            if (wait > TimeSpan.Zero)
                await _delay(wait, ct).ConfigureAwait(false);
            _lastRequestStartedAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            _pacingGate.Release();
        }
    }

    private void StartCooldown(TimeSpan delay)
    {
        lock (_cooldownSync)
        {
            var until = DateTimeOffset.UtcNow + delay;
            if (until > _cooldownUntil)
            {
                _cooldownUntil = until;
                _cooldownVersion++;
            }
        }
    }

    private async Task WaitForCooldownAsync(CancellationToken ct)
    {
        while (true)
        {
            DateTimeOffset until;
            long version;
            lock (_cooldownSync)
            {
                until = _cooldownUntil;
                version = _cooldownVersion;
            }

            var remaining = until - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
                return;

            await _delay(remaining, ct).ConfigureAwait(false);
            lock (_cooldownSync)
            {
                if (version == _cooldownVersion)
                {
                    _cooldownUntil = DateTimeOffset.MinValue;
                    return;
                }
            }
        }
    }

    private void IncreaseSpacing()
    {
        if (_requestSpacing <= TimeSpan.Zero)
            return;
        _requestSpacing = TimeSpan.FromMilliseconds(Math.Min(
            MaxRequestSpacing.TotalMilliseconds,
            _requestSpacing.TotalMilliseconds * 2));
    }

    private static GitHubResponse ToResponse(HttpResponseMessage response, string body)
    {
        var remaining = TryGetHeaderInt(response, "x-ratelimit-remaining");
        var limit = TryGetHeaderInt(response, "x-ratelimit-limit");
        DateTimeOffset? reset = TryGetHeaderInt(response, "x-ratelimit-reset") is { } unix && unix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(unix)
            : null;

        TimeSpan? retryAfter = null;
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            retryAfter = delta;
        }
        else if (response.Headers.RetryAfter?.Date is { } date)
        {
            var diff = date - DateTimeOffset.UtcNow;
            if (diff > TimeSpan.Zero)
                retryAfter = diff;
        }
        else if (response.Headers.TryGetValues("retry-after", out var retryValues) &&
                 int.TryParse(retryValues.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) &&
                 seconds > 0)
        {
            retryAfter = TimeSpan.FromSeconds(seconds);
        }

        return new GitHubResponse(response.StatusCode, body, remaining, limit, reset, retryAfter);
    }

    private static int? TryGetHeaderInt(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) &&
           int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    private static bool MentionsSecondaryLimit(string body)
        => body.Contains("secondary rate limit", StringComparison.OrdinalIgnoreCase) ||
           body.Contains("abuse detection", StringComparison.OrdinalIgnoreCase) ||
           body.Contains("temporarily blocked", StringComparison.OrdinalIgnoreCase);

    private static bool IsSecondaryRateLimitResponse(
        HttpStatusCode status,
        string body,
        int? rateLimitRemaining,
        TimeSpan? retryAfter,
        bool mentionsRateLimit)
    {
        if ((int)status is not (403 or 429))
            return false;
        if (MentionsSecondaryLimit(body))
            return true;
        // Primary hourly quota exhaustion reports remaining = 0; retrying before the reset cannot help.
        if (rateLimitRemaining == 0)
            return false;
        if (retryAfter is not null)
            return true;
        if (status == HttpStatusCode.TooManyRequests)
            return true;
        return mentionsRateLimit && rateLimitRemaining is > 0;
    }

    private static TimeSpan? GetRetryDelay(GitHubResponse response, int attempt)
    {
        if ((int)response.StatusCode is not (403 or 429))
            return null;
        var mentionsRateLimit = response.Body.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
        if (!IsSecondaryRateLimitResponse(response.StatusCode, response.Body, response.RateLimitRemaining, response.RetryAfter, mentionsRateLimit))
            return null;

        // GitHub recommends waiting at least one minute when no retry-after hint is present;
        // subsequent retries back off further.
        var delay = response.RetryAfter ?? TimeSpan.FromSeconds(DefaultSecondaryCooldown.TotalSeconds * (attempt + 1));
        if (delay < TimeSpan.FromSeconds(1))
            delay = TimeSpan.FromSeconds(1);
        return delay > MaxRetryDelay ? MaxRetryDelay : delay;
    }

    public async Task<GitHubRepoInfo> GetRepositoryAsync(string owner, string repo, string? token, CancellationToken ct = default)
    {
        var repoUrl = $"{ApiBase}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}";
        var response = await SendAsync(repoUrl, token, "application/vnd.github+json", ct).ConfigureAwait(false);
        if (!response.IsSuccess)
            throw CreateException(response);

        try
        {
            using var document = JsonDocument.Parse(response.Body);
            var githubOwner = GetString(document.RootElement, "owner", "login", fallback: owner);
            var githubRepo = GetString(document.RootElement, "name", fallback: repo);
            var languages = await GetLanguagesAsync(githubOwner, githubRepo, token, ct).ConfigureAwait(false);
            return ParseRepoInfo(document.RootElement, owner, repo, languages);
        }
        catch (JsonException ex)
        {
            throw new GitHubApiException(HttpStatusCode.BadGateway, $"Unexpected GitHub response: {ex.Message}");
        }
    }

    /// <summary>
    /// Lists repositories starred by a GitHub user. When <paramref name="owner"/> is empty the
    /// authenticated token account's stars are used (<c>/user/starred</c>); otherwise the public
    /// stars of any GitHub user are returned via <c>/users/{owner}/starred</c>.
    /// </summary>
    public Task<IReadOnlyList<GitHubListRepository>> GetStarredRepositoriesAsync(
        string? owner,
        string? token,
        CancellationToken ct = default)
    {
        var login = GitHubOwnerNames.Normalize(owner);
        var endpoint = string.IsNullOrEmpty(login)
            ? $"{ApiBase}/user/starred"
            : $"{ApiBase}/users/{Uri.EscapeDataString(login)}/starred";
        return GetRepoListAsync(
            page => $"{endpoint}?per_page=100&page={page}",
            token,
            "application/vnd.github.star+json",
            includeForks: true,
            parseStarWrapper: true,
            ct);
    }

    /// <summary>
    /// Lists repositories owned by a GitHub user or organization. When <paramref name="owner"/>
    /// is empty the authenticated token account's owned repositories are returned via
    /// <c>/user/repos</c>; otherwise public repositories of the specified user are fetched, with a
    /// fallback to the organization endpoint when the login belongs to an organization.
    /// </summary>
    public async Task<IReadOnlyList<GitHubListRepository>> GetRepositoriesAsync(
        string? owner,
        string? token,
        bool includeForks,
        CancellationToken ct = default)
    {
        var login = GitHubOwnerNames.Normalize(owner);
        if (string.IsNullOrEmpty(login))
        {
            if (string.IsNullOrWhiteSpace(token))
                throw new GitHubApiException(HttpStatusCode.Unauthorized,
                    "A GitHub token is required to list repositories of the current account.");
            return await GetRepoListAsync(
                page => $"{ApiBase}/user/repos?per_page=100&page={page}&sort=updated&affiliation=owner",
                token,
                "application/vnd.github+json",
                includeForks,
                parseStarWrapper: false,
                ct).ConfigureAwait(false);
        }

        IReadOnlyList<GitHubListRepository>? userRepos = null;
        try
        {
            userRepos = await GetRepoListAsync(
                page => $"{ApiBase}/users/{Uri.EscapeDataString(login)}/repos?per_page=100&page={page}&sort=updated",
                token,
                "application/vnd.github+json",
                includeForks,
                parseStarWrapper: false,
                ct).ConfigureAwait(false);
            if (userRepos.Count > 0)
                return userRepos;
        }
        catch (GitHubApiException ex) when (ex.IsNotFound)
        {
            // The login may be an organization rather than a user; try the org endpoint below.
        }

        try
        {
            var orgRepos = await GetRepoListAsync(
                page => $"{ApiBase}/orgs/{Uri.EscapeDataString(login)}/repos?per_page=100&page={page}&sort=updated",
                token,
                "application/vnd.github+json",
                includeForks,
                parseStarWrapper: false,
                ct).ConfigureAwait(false);
            return orgRepos.Count > 0 || userRepos is null ? orgRepos : userRepos;
        }
        catch (GitHubApiException ex) when (ex.IsNotFound)
        {
            if (userRepos is not null)
                return userRepos;
            throw new GitHubApiException(HttpStatusCode.NotFound, "GitHub user or organization not found.");
        }
    }

    private async Task<IReadOnlyList<GitHubListRepository>> GetRepoListAsync(
        Func<int, string> urlForPage,
        string? token,
        string accept,
        bool includeForks,
        bool parseStarWrapper,
        CancellationToken ct)
    {
        const int perPage = 100;
        const int maxPages = 100;
        var results = new List<GitHubListRepository>();
        for (var page = 1; page <= maxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            var response = await SendAsync(urlForPage(page), token, accept, ct).ConfigureAwait(false);
            if (!response.IsSuccess)
                throw CreateException(response);

            try
            {
                using var document = JsonDocument.Parse(response.Body);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    throw new GitHubApiException(HttpStatusCode.BadGateway, "Unexpected GitHub response.");
                var rawCount = document.RootElement.GetArrayLength();
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    var repoElement = element;
                    DateTimeOffset? starredAt = null;
                    if (parseStarWrapper &&
                        element.ValueKind == JsonValueKind.Object &&
                        element.TryGetProperty("repo", out var nested) &&
                        nested.ValueKind == JsonValueKind.Object)
                    {
                        repoElement = nested;
                        starredAt = GetDate(element, "starred_at");
                    }
                    if (repoElement.ValueKind != JsonValueKind.Object)
                        continue;
                    var isFork = repoElement.TryGetProperty("fork", out var forkElement) &&
                                 forkElement.ValueKind == JsonValueKind.True;
                    if (!includeForks && isFork)
                        continue;
                    var repo = ParseRepoInfo(repoElement);
                    var updatedAt = GetDate(repoElement, "pushed_at") ?? GetDate(repoElement, "updated_at");
                    results.Add(new GitHubListRepository(repo, isFork, starredAt, updatedAt));
                }

                if (rawCount < perPage)
                    break;
            }
            catch (JsonException ex)
            {
                throw new GitHubApiException(HttpStatusCode.BadGateway, $"Unexpected GitHub response: {ex.Message}");
            }
        }

        return results;
    }

    private static GitHubRepoInfo ParseRepoInfo(
        JsonElement root,
        string fallbackOwner = "",
        string fallbackRepo = "",
        IReadOnlyList<GitHubLanguageShare>? languages = null)
    {
        var owner = GetString(root, "owner", "login", fallback: fallbackOwner);
        var name = GetString(root, "name", fallback: fallbackRepo);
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
        var languageShares = languages ?? [];
        if (string.IsNullOrWhiteSpace(language) && languageShares.Count > 0)
            language = languageShares[0].Name;
        var license = GetString(root, "license", "spdx_id");
        if (license == "NOASSERTION")
            license = string.Empty;

        return new GitHubRepoInfo(
            Owner: owner,
            Name: name,
            FullName: GetString(root, "full_name", fallback: $"{owner}/{name}"),
            Description: GetString(root, "description"),
            Stars: GetInt(root, "stargazers_count"),
            Forks: GetInt(root, "forks_count"),
            Language: language,
            Topics: topics,
            License: license,
            Homepage: GetString(root, "homepage"),
            DefaultBranch: GetString(root, "default_branch"),
            HtmlUrl: GetString(root, "html_url", fallback: $"https://github.com/{owner}/{name}"),
            Archived: root.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True,
            Languages: languageShares);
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

    /// <summary>
    /// Downloads the repository archive (codeload zip of HEAD) and extracts text files whose archive
    /// path satisfies <paramref name="includePath"/>. Archive downloads are not rate limited by the
    /// GitHub REST API quota, which makes reading hundreds of markdown issue files practical.
    /// </summary>
    public async Task<IReadOnlyList<GitHubArchiveTextFile>> GetRepositoryArchiveTextFilesAsync(
        string owner,
        string repo,
        Func<string, bool> includePath,
        string? token,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(includePath);
        const long maxArchiveBytes = 64L * 1024 * 1024;
        const long maxEntryBytes = 4L * 1024 * 1024;
        const long maxTotalExtractedBytes = 64L * 1024 * 1024;

        var url = $"https://codeload.github.com/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/zip/HEAD";
        var effectiveToken = token;
        HttpResponseMessage? response = null;
        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Kumoa/1.0 (bookmark manager)");
            request.Headers.Accept.ParseAdd("application/zip");
            if (!string.IsNullOrWhiteSpace(effectiveToken))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", effectiveToken.Trim());
            response = await SendRequestAsync(request, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                redirect < MaxRedirects &&
                response.Headers.Location is { } location)
            {
                var currentUri = new Uri(url);
                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                var sameOrigin = string.Equals(currentUri.Scheme, nextUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(currentUri.Host, nextUri.Host, StringComparison.OrdinalIgnoreCase);
                url = nextUri.ToString();
                if (!sameOrigin)
                    effectiveToken = null;
                response.Dispose();
                response = null;
                continue;
            }
            break;
        }

        if (response is null)
            throw new GitHubApiException(HttpStatusCode.BadGateway, "Too many redirects while downloading the repository archive.");

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new GitHubApiException(
                    response.StatusCode,
                    $"GitHub archive request failed ({(int)response.StatusCode}).");
            }

            using var buffer = new MemoryStream();
            await using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                var chunk = new byte[81920];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > maxArchiveBytes)
                        throw new GitHubApiException(HttpStatusCode.BadGateway, "GitHub repository archive is too large.");
                    buffer.Write(chunk, 0, read);
                }
            }

            buffer.Position = 0;
            var results = new List<GitHubArchiveTextFile>();
            long extractedBytes = 0;
            try
            {
                using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var path = entry.FullName.Replace('\\', '/');
                    if (path.EndsWith('/') || entry.Name.Length == 0)
                        continue;
                    if (!includePath(path))
                        continue;
                    if (entry.Length <= 0 || entry.Length > maxEntryBytes)
                        continue;
                    if (extractedBytes + entry.Length > maxTotalExtractedBytes)
                        break;

                    await using var entryStream = entry.Open();
                    using var reader = new StreamReader(entryStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    var content = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                    extractedBytes += entry.Length;
                    results.Add(new GitHubArchiveTextFile(path, content));
                }
            }
            catch (InvalidDataException ex)
            {
                throw new GitHubApiException(HttpStatusCode.BadGateway, $"Unexpected GitHub archive: {ex.Message}");
            }
            return results;
        }
    }

    private async Task<JsonDocument?> TryGetJsonAsync(string url, string? token, string accept, CancellationToken ct)
    {
        try
        {
            var response = await SendAsync(url, token, accept, ct).ConfigureAwait(false);
            if (!response.IsSuccess)
                return null;
            return JsonDocument.Parse(response.Body);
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
        var readmeUrl = $"{ApiBase}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/readme";
        var response = await SendAsync(readmeUrl, token, "application/vnd.github.raw+json", ct).ConfigureAwait(false);
        if (!response.IsSuccess)
            return null;

        var cleaned = CleanReadme(response.Body);
        if (cleaned.Length == 0)
            return null;
        return cleaned.Length <= maxCharacters ? cleaned : cleaned[..maxCharacters];
    }

    public async Task<GitHubAccountInfo> TestTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new GitHubApiException(HttpStatusCode.Unauthorized, "GitHub token is empty.");

        var response = await SendAsync($"{ApiBase}/user", token, "application/vnd.github+json", ct).ConfigureAwait(false);
        if (!response.IsSuccess)
            throw CreateException(response);

        try
        {
            using var document = JsonDocument.Parse(response.Body);
            var root = document.RootElement;
            return new GitHubAccountInfo(GetString(root, "login"), GetString(root, "name"), response.RateLimitRemaining, response.RateLimitLimit);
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

    private static GitHubApiException CreateException(GitHubResponse response)
    {
        var status = response.StatusCode;
        var body = response.Body;
        var mentionsRateLimit = body.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
        var isSecondary = IsSecondaryRateLimitResponse(status, body, response.RateLimitRemaining, response.RetryAfter, mentionsRateLimit);
        var isRateLimited = (int)status is 403 or 429 &&
                            (isSecondary || mentionsRateLimit || response.RateLimitRemaining == 0 ||
                             response.RetryAfter is not null || status == HttpStatusCode.TooManyRequests);

        var message = status switch
        {
            HttpStatusCode.Unauthorized => "GitHub token is invalid or expired.",
            HttpStatusCode.Forbidden when isSecondary => "GitHub secondary rate limit exceeded. Too many requests were sent in a short time.",
            HttpStatusCode.Forbidden when isRateLimited => "GitHub API rate limit exceeded. Add a token in Settings to raise the limit.",
            HttpStatusCode.Forbidden => "GitHub denied access to this resource.",
            HttpStatusCode.NotFound => "Repository not found on GitHub.",
            HttpStatusCode.TooManyRequests when isSecondary => "GitHub secondary rate limit exceeded. Too many requests were sent in a short time.",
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

        return new GitHubApiException(status, message, isDmca, isRateLimited, isSecondary, response.RateLimitReset, response.RetryAfter);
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
