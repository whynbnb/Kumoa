namespace Kumoa.Core.Models;

/// <summary>Lifecycle of the LLM analysis attached to a link.</summary>
public enum AnalysisStatus
{
    New = 0,
    Analyzing = 1,
    Done = 2,
    Failed = 3,
}

public static class TagSources
{
    public const string Manual = "manual";
    public const string Llm = "llm";
    public const string GitHub = "github";
    public const string Imported = "imported";
}

/// <summary>A bookmark parsed from a browser export before it is persisted.</summary>
public sealed class BookmarkEntry
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public string SourceBrowser { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset? AddedAtUtc { get; set; }
}

public sealed record BookmarkParseResult(
    IReadOnlyList<BookmarkEntry> Entries,
    string Browser,
    string Format);

public sealed record ImportResult(int Total, int Added, int Skipped)
{
    public int Duplicates => Skipped;
}

/// <summary>The persisted representation of a saved web link.</summary>
public sealed class LinkRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = string.Empty;
    public string NormalizedUrl { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public string SourceBrowser { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ImportedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public AnalysisStatus AnalysisStatus { get; set; } = AnalysisStatus.New;
    public string AnalysisError { get; set; } = string.Empty;
    public DateTimeOffset? AnalyzedAtUtc { get; set; }
    public string AnalysisProviderName { get; set; } = string.Empty;
    public string AnalysisModel { get; set; } = string.Empty;

    public bool IsGitHub { get; set; }
    public string GitHubOwner { get; set; } = string.Empty;
    public string GitHubRepo { get; set; } = string.Empty;
    public string GitHubDescription { get; set; } = string.Empty;
    public int GitHubStars { get; set; }
    public int GitHubForks { get; set; }
    public string GitHubLanguage { get; set; } = string.Empty;
    public List<string> GitHubTopics { get; set; } = [];
    public string GitHubLicense { get; set; } = string.Empty;
    public string GitHubHomepage { get; set; } = string.Empty;
    public string GitHubDefaultBranch { get; set; } = string.Empty;
    public string GitHubHtmlUrl { get; set; } = string.Empty;
    public bool GitHubArchived { get; set; }
    public DateTimeOffset? GitHubSyncedAtUtc { get; set; }

    /// <summary>Union of manual, imported, GitHub-derived and LLM tags.</summary>
    public List<string> Tags { get; set; } = [];

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;
    public bool HasGitHubRepo => IsGitHub && !string.IsNullOrWhiteSpace(GitHubOwner) && !string.IsNullOrWhiteSpace(GitHubRepo);

    /// <summary>Creates an independent copy, used when work is handed to background analysis threads.</summary>
    public LinkRecord Clone() => new()
    {
        Id = Id,
        Url = Url,
        NormalizedUrl = NormalizedUrl,
        Title = Title,
        Description = Description,
        Summary = Summary,
        Category = Category,
        FolderPath = FolderPath,
        SourceBrowser = SourceBrowser,
        SourceFile = SourceFile,
        Domain = Domain,
        IsFavorite = IsFavorite,
        CreatedAtUtc = CreatedAtUtc,
        ImportedAtUtc = ImportedAtUtc,
        AnalysisStatus = AnalysisStatus,
        AnalysisError = AnalysisError,
        AnalyzedAtUtc = AnalyzedAtUtc,
        AnalysisProviderName = AnalysisProviderName,
        AnalysisModel = AnalysisModel,
        IsGitHub = IsGitHub,
        GitHubOwner = GitHubOwner,
        GitHubRepo = GitHubRepo,
        GitHubDescription = GitHubDescription,
        GitHubStars = GitHubStars,
        GitHubForks = GitHubForks,
        GitHubLanguage = GitHubLanguage,
        GitHubTopics = [.. GitHubTopics],
        GitHubLicense = GitHubLicense,
        GitHubHomepage = GitHubHomepage,
        GitHubDefaultBranch = GitHubDefaultBranch,
        GitHubHtmlUrl = GitHubHtmlUrl,
        GitHubArchived = GitHubArchived,
        GitHubSyncedAtUtc = GitHubSyncedAtUtc,
        Tags = [.. Tags],
    };
}

public sealed record GitHubRepoInfo(
    string Owner,
    string Name,
    string FullName,
    string Description,
    int Stars,
    int Forks,
    string Language,
    IReadOnlyList<string> Topics,
    string License,
    string Homepage,
    string DefaultBranch,
    string HtmlUrl,
    bool Archived);

public sealed record GitHubAccountInfo(string Login, string Name, int? RateLimitRemaining, int? RateLimitLimit);

public sealed record PageMetadata(string Title, string Description, string SiteName, string Excerpt);

public sealed record AnalysisResult(string Summary, IReadOnlyList<string> Tags, string Category);

public sealed record LlmProviderTestResult(bool Success, string Message, TimeSpan Elapsed, string Reply);

public sealed record AnalysisOutcome(
    string LinkId,
    string Summary,
    string Category,
    IReadOnlyList<string> Tags,
    bool GitHubSynced,
    string Warning);

public sealed class SettingsModel
{
    public string Language { get; set; } = "zh-CN";
    public string Theme { get; set; } = "System";
    public string ActiveProviderId { get; set; } = string.Empty;
    public bool FetchPageMetadata { get; set; } = true;
    public bool AutoAnalyzeAfterImport { get; set; }
    public string GitHubToken { get; set; } = string.Empty;

    /// <summary>Optional explicit proxy URL (http, https, socks5). Empty means use the system proxy.</summary>
    public string ProxyUrl { get; set; } = string.Empty;

    /// <summary>When true, localhost and private LAN addresses bypass the explicit proxy.</summary>
    public bool ProxyBypassLocal { get; set; } = true;
}

public sealed class LlmProviderConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;

    public LlmProviderConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        BaseUrl = BaseUrl,
        ApiKey = ApiKey,
        Model = Model,
    };
}

public sealed class ProviderStore
{
    public List<LlmProviderConfig> Providers { get; set; } = [];
}
