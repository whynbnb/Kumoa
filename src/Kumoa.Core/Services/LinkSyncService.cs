using Kumoa.Core.Models;
using Kumoa.Core.Storage;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Services;

/// <summary>
/// Refreshes configured remote link-sync sources from GitHub into the staging table and schedules
/// automatic refreshes. Synced links never enter the bookmark library until the user merges them.
/// </summary>
public sealed class LinkSyncService
{
    private readonly LinkRepository _repository;
    private readonly GitHubService _github;
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    public LinkSyncService(LinkRepository repository, GitHubService github)
    {
        _repository = repository;
        _github = github;
    }

    /// <summary>Fetches the remote list and replaces the source's staged snapshot.</summary>
    public async Task<SyncRunResult> SyncSourceAsync(string sourceId, string? token, CancellationToken ct = default)
    {
        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var source = await _repository.GetSyncSourceAsync(sourceId, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("SYNC_SOURCE_NOT_FOUND");
            try
            {
                var items = await FetchItemsAsync(source, token, ct).ConfigureAwait(false);
                return await _repository.ApplySyncSnapshotAsync(source.Id, items, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                try
                {
                    await _repository.RecordSyncFailureAsync(source.Id, ex.Message, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Keep the original sync error if recording the failure also fails.
                }
                throw;
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>
    /// Syncs automatic sources whose configured interval has elapsed since their last attempt.
    /// Individual failures are recorded on the source and never stop the other sources.
    /// </summary>
    public async Task<IReadOnlyList<SyncRunResult>> SyncDueSourcesAsync(
        string? token,
        CancellationToken ct = default)
    {
        var sources = await _repository.GetSyncSourcesAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var results = new List<SyncRunResult>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            if (!source.IsAutoSync)
                continue;
            var interval = TimeSpan.FromHours(SyncModes.NormalizeIntervalHours(source.IntervalHours));
            var lastAttempt = source.LastAttemptAtUtc ?? DateTimeOffset.MinValue;
            if (now - lastAttempt < interval)
                continue;
            try
            {
                results.Add(await SyncSourceAsync(source.Id, token, ct).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Failure details are stored on the source by SyncSourceAsync.
            }
        }
        return results;
    }

    private async Task<IReadOnlyList<SyncItemRecord>> FetchItemsAsync(
        SyncSourceRecord source,
        string? token,
        CancellationToken ct)
    {
        var kind = LinkSyncKinds.Normalize(source.Kind);
        if (LinkSyncKinds.IsWeekly(kind))
            return await FetchWeeklyItemsAsync(source, kind, token, ct).ConfigureAwait(false);

        IReadOnlyList<GitHubListRepository> repositories;
        if (kind == LinkSyncKinds.GitHubRepos)
            repositories = await _github.GetRepositoriesAsync(source.Owner, token, source.IncludeForks, ct).ConfigureAwait(false);
        else if (kind == LinkSyncKinds.GitHubStars)
            repositories = await _github.GetStarredRepositoriesAsync(source.Owner, token, ct).ConfigureAwait(false);
        else
            throw new InvalidOperationException($"Unsupported sync source kind: {kind}");

        var now = DateTimeOffset.UtcNow;
        var result = new List<SyncItemRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in repositories)
        {
            ct.ThrowIfCancellationRequested();
            var repo = entry.Repo;
            var url = !string.IsNullOrWhiteSpace(repo.HtmlUrl)
                ? repo.HtmlUrl
                : $"https://github.com/{repo.Owner}/{repo.Name}";
            if (!UrlNormalizer.TryNormalize(url, out var normalized, out var uri) || uri is null)
                continue;
            if (!seen.Add(normalized))
                continue;

            var fullName = !string.IsNullOrWhiteSpace(repo.FullName)
                ? repo.FullName
                : $"{repo.Owner}/{repo.Name}";
            result.Add(new SyncItemRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                SourceId = source.Id,
                Url = uri.ToString(),
                NormalizedUrl = normalized,
                Title = fullName,
                Description = repo.Description ?? string.Empty,
                FullName = fullName,
                Owner = repo.Owner ?? string.Empty,
                RepoName = repo.Name ?? string.Empty,
                Stars = repo.Stars,
                Forks = repo.Forks,
                Language = repo.Language ?? string.Empty,
                Topics = [.. repo.Topics ?? []],
                License = repo.License ?? string.Empty,
                Homepage = repo.Homepage ?? string.Empty,
                DefaultBranch = repo.DefaultBranch ?? string.Empty,
                HtmlUrl = !string.IsNullOrWhiteSpace(repo.HtmlUrl) ? repo.HtmlUrl : uri.ToString(),
                Archived = repo.Archived,
                IsFork = entry.IsFork,
                IsInSource = true,
                SortOrder = result.Count,
                StarredAtUtc = entry.StarredAtUtc,
                RemoteUpdatedAtUtc = entry.UpdatedAtUtc,
                FirstSeenAtUtc = now,
                LastSeenAtUtc = now,
            });
        }
        return result;
    }

    private async Task<IReadOnlyList<SyncItemRecord>> FetchWeeklyItemsAsync(
        SyncSourceRecord source,
        string kind,
        string? token,
        CancellationToken ct)
    {
        var repository = WeeklyRepositoryParser.RepositoryFor(kind);
        // Weekly repositories are fixed public repositories. Do not forward the configured token
        // to codeload: an invalid/expired token makes codeload return 404 instead of the archive.
        var files = await _github.GetRepositoryArchiveTextFilesAsync(
            repository.Owner,
            repository.Repo,
            path => WeeklyRepositoryParser.TryGetIssueNumber(kind, path, out _),
            token: null,
            ct).ConfigureAwait(false);

        var issueFiles = files
            .Select(file => (
                File: file,
                IsIssue: WeeklyRepositoryParser.TryGetIssueNumber(kind, file.Path, out var issueNumber),
                IssueNumber: issueNumber))
            .Where(x => x.IsIssue)
            .GroupBy(x => x.IssueNumber)
            .Select(group => group.OrderBy(x => x.File.Path.Length).First())
            .OrderByDescending(x => x.IssueNumber)
            .ToList();

        if (issueFiles.Count == 0)
            throw new InvalidOperationException("No weekly issue files were found in the repository archive.");

        var parsed = new List<WeeklyParsedLink>();
        foreach (var issue in issueFiles)
        {
            ct.ThrowIfCancellationRequested();
            var links = WeeklyRepositoryParser.ParseIssue(kind, issue.File.Content, issue.IssueNumber);
            parsed.AddRange(links);
        }

        if (parsed.Count == 0)
            throw new InvalidOperationException("No content links were parsed from the weekly repository.");

        var now = DateTimeOffset.UtcNow;
        var result = new List<SyncItemRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in parsed)
        {
            ct.ThrowIfCancellationRequested();
            if (source.OnlyGitHubRepos && !link.IsGitHubRepository)
                continue;
            if (!seen.Add(link.NormalizedUrl))
                continue;

            result.Add(new SyncItemRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                SourceId = source.Id,
                Url = link.Url,
                NormalizedUrl = link.NormalizedUrl,
                Title = link.Title,
                Description = link.Description,
                FullName = string.Empty,
                Owner = link.GitHubOwner,
                RepoName = link.GitHubRepo,
                IsInSource = true,
                SortOrder = result.Count,
                IssueTitle = link.IssueTitle,
                IssueNumber = link.IssueNumber,
                Section = link.Section,
                IssueYear = link.IssueYear,
                IssueMonth = link.IssueMonth,
                FirstSeenAtUtc = now,
                LastSeenAtUtc = now,
            });
        }
        return result;
    }
}
