namespace Kumoa.Core.Models;

/// <summary>Supported remote link-sync source kinds.</summary>
public static class LinkSyncKinds
{
    /// <summary>Repositories starred by a GitHub user (or by the token account when owner is empty).</summary>
    public const string GitHubStars = "github-stars";

    /// <summary>Repositories owned by a GitHub user / organization (or by the token account when owner is empty).</summary>
    public const string GitHubRepos = "github-repos";

    /// <summary>Issues published in 521xueweihan/HelloGitHub.</summary>
    public const string HelloGitHubWeekly = "hellogithub-weekly";

    /// <summary>Issues published in ruanyf/weekly (科技爱好者周刊).</summary>
    public const string RuanYifengWeekly = "ruanyf-weekly";

    /// <summary>Issues published in eryajf/learning-weekly (学习周刊).</summary>
    public const string EryajfWeekly = "eryajf-weekly";

    public static bool IsValid(string? kind)
        => kind is GitHubStars or GitHubRepos or HelloGitHubWeekly or RuanYifengWeekly or EryajfWeekly;

    public static bool IsWeekly(string? kind)
    {
        var normalized = Normalize(kind);
        return normalized is HelloGitHubWeekly or RuanYifengWeekly or EryajfWeekly;
    }

    public static bool IsGitHubList(string? kind)
    {
        var normalized = Normalize(kind);
        return normalized is GitHubStars or GitHubRepos;
    }

    public static string Normalize(string? kind)
    {
        var value = (kind ?? string.Empty).Trim();
        if (value.Length == 0)
            return GitHubStars;
        if (string.Equals(value, GitHubRepos, StringComparison.OrdinalIgnoreCase))
            return GitHubRepos;
        if (string.Equals(value, HelloGitHubWeekly, StringComparison.OrdinalIgnoreCase))
            return HelloGitHubWeekly;
        if (string.Equals(value, RuanYifengWeekly, StringComparison.OrdinalIgnoreCase))
            return RuanYifengWeekly;
        if (string.Equals(value, EryajfWeekly, StringComparison.OrdinalIgnoreCase))
            return EryajfWeekly;
        return string.Equals(value, GitHubStars, StringComparison.OrdinalIgnoreCase)
            ? GitHubStars
            : value.ToLowerInvariant();
    }
}

/// <summary>How merged weekly links are grouped into subfolders under the target folder.</summary>
public static class WeeklyFolderLayouts
{
    /// <summary>All links go directly into the target folder.</summary>
    public const string Flat = "flat";

    /// <summary>One subfolder per year (for example 2026).</summary>
    public const string Year = "year";

    /// <summary>One subfolder per month (for example 2026-12).</summary>
    public const string Month = "month";

    /// <summary>One subfolder per issue (default), named after the issue title.</summary>
    public const string Issue = "issue";

    public static string Normalize(string? layout)
        => (layout ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            Flat => Flat,
            Year => Year,
            Month => Month,
            Issue => Issue,
            _ => Issue,
        };

    public static string NormalizeForSource(string kind, string? layout)
        => LinkSyncKinds.IsWeekly(kind) ? Normalize(layout) : Flat;
}

/// <summary>How a sync source is refreshed: only when requested, or automatically when due.</summary>
public static class SyncModes
{
    public const string Manual = "manual";
    public const string Auto = "auto";

    public static string Normalize(string? mode)
        => string.Equals(mode?.Trim(), Auto, StringComparison.OrdinalIgnoreCase) ? Auto : Manual;

    public static int NormalizeIntervalHours(int hours)
        => hours switch
        {
            < 1 => 24,
            > 720 => 720,
            _ => hours,
        };

    public static IReadOnlyList<int> IntervalHoursOptions { get; } = [6, 12, 24, 72, 168];
}

/// <summary>Normalization and validation helpers for GitHub user / organization logins.</summary>
public static class GitHubOwnerNames
{
    public static string Normalize(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.StartsWith('@'))
            value = value[1..];
        value = value.TrimEnd('/');
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase)))
        {
            var path = uri.AbsolutePath.Trim('/');
            var slash = path.IndexOf('/');
            value = slash >= 0 ? path[..slash] : path;
        }
        return value.Trim();
    }

    /// <summary>Empty logins are allowed and mean "use the configured GitHub token's account".</summary>
    public static bool IsValid(string? login)
    {
        var value = (login ?? string.Empty).Trim();
        if (value.Length == 0)
            return true;
        if (value.Length > 39)
            return false;
        if (!char.IsLetterOrDigit(value[0]) || value[^1] == '-')
            return false;
        return value.All(c => char.IsLetterOrDigit(c) || c == '-');
    }
}

/// <summary>One repository returned by a GitHub list endpoint used for sync.</summary>
public sealed record GitHubListRepository(
    GitHubRepoInfo Repo,
    bool IsFork,
    DateTimeOffset? StarredAtUtc,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>A configured link-sync source (GitHub stars or repositories) with staged-item counts.</summary>
public sealed class SyncSourceRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = LinkSyncKinds.GitHubStars;
    public string Owner { get; set; } = string.Empty;
    public string TargetFolder { get; set; } = string.Empty;
    public string SyncMode { get; set; } = SyncModes.Manual;
    public int IntervalHours { get; set; } = 24;
    public bool IncludeForks { get; set; }

    /// <summary>Weekly sources only: keep just GitHub repository links from the parsed content.</summary>
    public bool OnlyGitHubRepos { get; set; }

    /// <summary>Weekly sources only: flat / year / month / issue subfolder layout (default issue).</summary>
    public string FolderLayout { get; set; } = WeeklyFolderLayouts.Issue;

    public DateTimeOffset? LastAttemptAtUtc { get; set; }
    public DateTimeOffset? LastSyncAtUtc { get; set; }
    public string LastSyncError { get; set; } = string.Empty;
    public int LastSyncNewCount { get; set; }
    public int LastSyncRemovedCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Number of links currently present in the source staging list.</summary>
    public int ItemCount { get; set; }

    /// <summary>Number of present staged links already merged into the library.</summary>
    public int MergedCount { get; set; }

    /// <summary>Number of present staged links that still need user review / merging.</summary>
    public int PendingCount { get; set; }

    public bool IsAutoSync => SyncModes.Normalize(SyncMode) == SyncModes.Auto;
}

/// <summary>
/// One staged link fetched from a sync source. Staged items never appear in the library until
/// the user explicitly merges them.
/// </summary>
public sealed class SyncItemRecord
{
    public string Id { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string NormalizedUrl { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;
    public string RepoName { get; set; } = string.Empty;
    public int Stars { get; set; }
    public int Forks { get; set; }
    public string Language { get; set; } = string.Empty;
    public List<string> Topics { get; set; } = [];
    public string License { get; set; } = string.Empty;
    public string Homepage { get; set; } = string.Empty;
    public string DefaultBranch { get; set; } = string.Empty;
    public string HtmlUrl { get; set; } = string.Empty;
    public bool Archived { get; set; }
    public bool IsFork { get; set; }
    public bool IsInSource { get; set; } = true;
    public int SortOrder { get; set; }

    /// <summary>Weekly source issue heading (for example "《HelloGitHub》第 128 期").</summary>
    public string IssueTitle { get; set; } = string.Empty;

    /// <summary>Weekly source issue number parsed from the content file name.</summary>
    public int? IssueNumber { get; set; }

    /// <summary>Weekly source section heading (for example "工具" or "Python 项目").</summary>
    public string Section { get; set; } = string.Empty;

    /// <summary>Weekly source issue publication year (used by the year/month folder layouts).</summary>
    public int? IssueYear { get; set; }

    /// <summary>Weekly source issue publication month (used by the month folder layout).</summary>
    public int? IssueMonth { get; set; }

    public DateTimeOffset? StarredAtUtc { get; set; }
    public DateTimeOffset? RemoteUpdatedAtUtc { get; set; }
    public DateTimeOffset FirstSeenAtUtc { get; set; }
    public DateTimeOffset LastSeenAtUtc { get; set; }

    /// <summary>Active library link this item was merged into; empty when not merged (or link was deleted).</summary>
    public string MergedLinkId { get; set; } = string.Empty;

    public DateTimeOffset? MergedAtUtc { get; set; }

    /// <summary>Active library link with the same URL (computed when reading items).</summary>
    public string ExistingLinkId { get; set; } = string.Empty;

    public bool IsMerged => !string.IsNullOrWhiteSpace(MergedLinkId);
    public bool IsInLibrary => IsMerged || !string.IsNullOrWhiteSpace(ExistingLinkId);
}

/// <summary>Outcome of refreshing one sync source's staged list from GitHub.</summary>
public sealed record SyncRunResult(string SourceId, string SourceName, int Total, int NewCount, int RemovedCount);

/// <summary>Outcome of merging staged sync items into the main bookmark library.</summary>
public sealed record SyncMergeResult(
    int Added,
    int Existing,
    int Skipped,
    IReadOnlyList<string> AddedLinkIds,
    int Shared = 0)
{
    public int TotalProcessed => Added + Existing + Skipped;
}


/// <summary>Markdown layout used by one supported weekly repository.</summary>
public enum WeeklyRepositoryFormat
{
    HelloGitHub,
    RuanYifeng,
    Eryajf,
}

/// <summary>One content link extracted from a weekly issue.</summary>
public sealed record WeeklyParsedLink(
    string Url,
    string NormalizedUrl,
    string Title,
    string Description,
    string IssueTitle,
    int IssueNumber,
    string Section,
    string GitHubOwner,
    string GitHubRepo,
    int? IssueYear = null,
    int? IssueMonth = null)
{
    public bool IsGitHubRepository => GitHubOwner.Length > 0 && GitHubRepo.Length > 0;
}

/// <summary>One text file extracted from a repository zip archive used by weekly parsing.</summary>
public sealed record GitHubArchiveTextFile(string Path, string Content);
