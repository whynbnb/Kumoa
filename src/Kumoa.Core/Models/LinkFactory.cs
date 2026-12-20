using Kumoa.Core.Utilities;

namespace Kumoa.Core.Models;

public static class LinkFactory
{
    public static LinkRecord FromBookmark(BookmarkEntry entry)
    {
        if (!UrlNormalizer.TryNormalize(entry.Url, out var normalized, out var uri) || uri is null)
            throw new ArgumentException("The bookmark URL is not a valid HTTP(S) address.", nameof(entry));

        var now = DateTimeOffset.UtcNow;
        var isGitHubHost = GitHubUrl.IsGitHubHost(uri);
        var hasRepo = GitHubUrl.TryParseRepo(uri.ToString(), out var owner, out var repo);

        return new LinkRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Url = uri.ToString(),
            NormalizedUrl = normalized,
            Title = string.IsNullOrWhiteSpace(entry.Title) ? UrlNormalizer.GetDomain(uri.ToString()) : entry.Title.Trim(),
            Description = entry.Description.Trim(),
            FolderPath = string.IsNullOrWhiteSpace(entry.FolderPath)
                ? FolderPaths.ToDisplay(FolderPaths.NormalizeSegments(entry.FolderSegments))
                : entry.FolderPath.Trim(),
            SortOrder = entry.SortOrder,
            SourceBrowser = entry.SourceBrowser,
            SourceFile = entry.SourceFile,
            Domain = UrlNormalizer.GetDomain(uri.ToString()),
            CreatedAtUtc = entry.AddedAtUtc ?? now,
            ImportedAtUtc = now,
            IsGitHub = isGitHubHost,
            GitHubOwner = hasRepo ? owner : string.Empty,
            GitHubRepo = hasRepo ? repo : string.Empty,
            AnalysisStatus = AnalysisStatus.New,
            Tags = TagNormalizer.Normalize(entry.Tags),
        };
    }

    public static LinkRecord CreateManual(string url, string title, string folderPath, string description, IEnumerable<string> tags)
    {
        var entry = new BookmarkEntry
        {
            Url = url,
            Title = title,
            FolderPath = folderPath,
            Description = description,
            SourceBrowser = "Manual",
            Tags = tags.ToList(),
        };
        return FromBookmark(entry);
    }

    public static void ApplyGitHubInfo(LinkRecord link, GitHubRepoInfo info)
    {
        var languages = (info.Languages ?? [])
            .Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Bytes > 0)
            .OrderByDescending(l => l.Bytes)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        link.IsGitHub = true;
        link.GitHubOwner = info.Owner;
        link.GitHubRepo = info.Name;
        link.GitHubDescription = info.Description;
        link.GitHubStars = info.Stars;
        link.GitHubForks = info.Forks;
        link.GitHubLanguage = !string.IsNullOrWhiteSpace(info.Language)
            ? info.Language
            : languages.FirstOrDefault()?.Name ?? string.Empty;
        link.GitHubLanguages = languages;
        link.GitHubTopics = info.Topics.ToList();
        link.GitHubLicense = info.License;
        link.GitHubHomepage = info.Homepage;
        link.GitHubDefaultBranch = info.DefaultBranch;
        link.GitHubHtmlUrl = info.HtmlUrl;
        link.GitHubArchived = info.Archived;
        link.GitHubSyncedAtUtc = DateTimeOffset.UtcNow;
        link.GitHubLatestReleaseTag = info.LatestReleaseTag;
        link.GitHubLatestReleaseAtUtc = info.LatestReleaseAtUtc;
        link.GitHubLatestTag = info.LatestTag;
        link.GitHubLatestTagAtUtc = info.LatestTagAtUtc;
        link.GitHubLatestCommitAtUtc = info.LatestCommitAtUtc;
        link.GitHubLatestCommitSha = info.LatestCommitSha;
        link.GitHubDmca = false;
    }
}
