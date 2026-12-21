using System.Text.Json.Serialization;

namespace Kumoa.Core.Models;

/// <summary>Lifecycle of the LLM analysis attached to a link.</summary>
public enum AnalysisStatus
{
    New = 0,
    Analyzing = 1,
    Done = 2,
    Failed = 3,
    /// <summary>LLM analysis was intentionally skipped (for example a GitHub DMCA takedown).</summary>
    Skipped = 4,
}

/// <summary>Result of the most recent link health check.</summary>
public enum LinkHealthStatus
{
    Unknown = 0,
    Ok = 1,
    Broken = 2,
    Restricted = 3,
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

    /// <summary>Full folder path formatted for display, e.g. <c>Bookmarks bar / Dev / Tools</c>.</summary>
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>Exact folder names from the root to the bookmark's parent folder (unlimited depth).</summary>
    public List<string> FolderSegments { get; set; } = [];

    /// <summary>Original position of the bookmark in its import (0-based).</summary>
    public int SortOrder { get; set; }

    public string SourceBrowser { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset? AddedAtUtc { get; set; }
}

/// <summary>A folder node parsed from a browser export. Folders can be empty and nested to any depth.</summary>
public sealed class BookmarkFolder
{
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public List<BookmarkFolder> Children { get; set; } = [];
}

public sealed record BookmarkParseResult(
    IReadOnlyList<BookmarkEntry> Entries,
    string Browser,
    string Format,
    IReadOnlyList<BookmarkFolder> Folders);

/// <summary>A persisted folder in the hierarchical bookmark tree.</summary>
public sealed class FolderRecord
{
    public string Id { get; set; } = string.Empty;
    public string ParentId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int Depth { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset ImportedAtUtc { get; set; }

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public string DeletedBatchId { get; set; } = string.Empty;
}

/// <summary>
/// A hierarchical virtual folder. Unlike normal folders and tags it owns reference-counted link
/// memberships that can be shared with normal folders and other virtual folders.
/// </summary>
public sealed class VirtualFolderRecord
{
    public string Id { get; set; } = string.Empty;
    public string ParentId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int Depth { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset ImportedAtUtc { get; set; }

    /// <summary>Whether virtual-only links in this folder count toward library totals and default analysis.</summary>
    public bool IncludeInTotalsAndAnalysis { get; set; }

    /// <summary>Always true; distinguishes virtual folders from normal folders in presentation models.</summary>
    public bool IsVirtual => true;

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public string DeletedBatchId { get; set; } = string.Empty;
}

public sealed record VirtualFolderDeleteResult(int FoldersDeleted, int MembershipsRemoved, int LinksDeleted)
{
    public int LinksUnlinked => MembershipsRemoved;
}

public sealed record LinkDetachResult(int Detached, int Trashed);

public sealed record VirtualFolderConversionResult(
    string VirtualFolderId,
    int FoldersConverted,
    int LinksLinked)
{
    public int FoldersCreated { get; init; }
}

public sealed record ImportResult(int Total, int Added, int Skipped, int FoldersAdded = 0)
{
    public int Duplicates => Skipped;

    /// <summary>Id of the tracked import source, when the import was attributed to one.</summary>
    public string SourceId { get; init; } = string.Empty;

    /// <summary>Id of the recorded import run, when the import was attributed to a source.</summary>
    public string RunId { get; init; } = string.Empty;

    /// <summary>Display name of the tracked collection (its first imported file name).</summary>
    public string SourceName { get; init; } = string.Empty;

    /// <summary>True when a previous import of the same bookmark collection was recognised.</summary>
    public bool IsRecognizedSource { get; init; }

    /// <summary>Changes compared with the previous import of the same collection.</summary>
    public ImportDiff? Diff { get; init; }
}

public sealed record FolderDeleteResult(int FoldersDeleted, int LinksDeleted);

/// <summary>The persisted representation of a saved web link.</summary>
public sealed class LinkRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = string.Empty;
    public string NormalizedUrl { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;

    /// <summary>True when the user explicitly customized the title; automatic title cleanup leaves it alone.</summary>
    public bool TitleCustomized { get; set; }

    public string Description { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;

    /// <summary>Id of the containing folder in <c>kumoa_folder</c>; empty for unfiled links.</summary>
    public string FolderId { get; set; } = string.Empty;

    /// <summary>Full display path derived from the folder hierarchy.</summary>
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>Virtual folders that reference this link (shared, reference-counted).</summary>
    [JsonIgnore]
    public List<string> VirtualFolderIds { get; set; } = [];

    /// <summary>Display paths of the virtual folders referencing this link.</summary>
    [JsonIgnore]
    public List<string> VirtualFolderPaths { get; set; } = [];

    /// <summary>Total active references: normal library reference plus virtual folder memberships.</summary>
    public int ReferenceCount { get; set; } = 1;

    /// <summary>True when this link owns its normal folder / library root reference.</summary>
    public bool HasBaseReference { get; set; } = true;

    /// <summary>Special marker: true when the link belongs to at least one virtual folder.</summary>
    [JsonIgnore]
    public bool IsVirtual => VirtualFolderIds.Count > 0;

    /// <summary>True when the link is kept alive exclusively by virtual folder references.</summary>
    [JsonIgnore]
    public bool IsVirtualOnly => IsVirtual && !HasBaseReference;

    /// <summary>Original import order, preserved inside folders when sorting.</summary>
    public int SortOrder { get; set; }

    /// <summary>Optional user-defined order used by the manual sort mode (null falls back to SortOrder).</summary>
    public int? ManualOrder { get; set; }

    public string SourceBrowser { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;

    /// <summary>Id of the tracked import run that added this link (empty for manual or untracked imports).</summary>
    public string ImportRunId { get; set; } = string.Empty;

    public string Domain { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public bool IsArchived { get; set; }
    public DateTimeOffset? ArchivedAtUtc { get; set; }

    /// <summary>Latest link health check result (persisted on the link).</summary>
    public LinkHealthStatus LinkHealth { get; set; } = LinkHealthStatus.Unknown;
    public int LinkHealthHttpStatus { get; set; }
    public string LinkHealthError { get; set; } = string.Empty;
    public DateTimeOffset? LinkHealthCheckedAtUtc { get; set; }

    /// <summary>True when the link is in the trash (soft deleted); only set on trash records.</summary>
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public string DeletedBatchId { get; set; } = string.Empty;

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

    /// <summary>Language breakdown from GitHub's /languages endpoint, ordered by bytes descending.</summary>
    public List<GitHubLanguageShare> GitHubLanguages { get; set; } = [];

    public List<string> GitHubTopics { get; set; } = [];
    public string GitHubLicense { get; set; } = string.Empty;
    public string GitHubHomepage { get; set; } = string.Empty;
    public string GitHubDefaultBranch { get; set; } = string.Empty;
    public string GitHubHtmlUrl { get; set; } = string.Empty;
    public bool GitHubArchived { get; set; }
    public DateTimeOffset? GitHubSyncedAtUtc { get; set; }
    public string GitHubLatestReleaseTag { get; set; } = string.Empty;
    public DateTimeOffset? GitHubLatestReleaseAtUtc { get; set; }
    public string GitHubLatestTag { get; set; } = string.Empty;
    public DateTimeOffset? GitHubLatestTagAtUtc { get; set; }
    public DateTimeOffset? GitHubLatestCommitAtUtc { get; set; }
    public string GitHubLatestCommitSha { get; set; } = string.Empty;

    /// <summary>True when GitHub reported a DMCA takedown (HTTP 451); LLM analysis is skipped.</summary>
    public bool GitHubDmca { get; set; }

    /// <summary>Union of manual, imported, GitHub-derived and LLM tags.</summary>
    public List<string> Tags { get; set; } = [];

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;

    [JsonIgnore]
    public bool HasGitHubRepo => IsGitHub && !string.IsNullOrWhiteSpace(GitHubOwner) && !string.IsNullOrWhiteSpace(GitHubRepo);

    /// <summary>
    /// Value equality for every persisted field. Used by the UI to skip needless notifications when
    /// a full reload produces an identically-valued record from the database.
    /// </summary>
    public bool ContentEquals(LinkRecord? other)
    {
        if (other is null || ReferenceEquals(this, other))
            return ReferenceEquals(this, other);
        return Id == other.Id &&
               Url == other.Url &&
               NormalizedUrl == other.NormalizedUrl &&
               Title == other.Title &&
               TitleCustomized == other.TitleCustomized &&
               Description == other.Description &&
               Summary == other.Summary &&
               Category == other.Category &&
               FolderId == other.FolderId &&
               FolderPath == other.FolderPath &&
               ReferenceCount == other.ReferenceCount &&
               HasBaseReference == other.HasBaseReference &&
               VirtualFolderIds.SequenceEqual(other.VirtualFolderIds) &&
               VirtualFolderPaths.SequenceEqual(other.VirtualFolderPaths) &&
               SortOrder == other.SortOrder &&
               ManualOrder == other.ManualOrder &&
               SourceBrowser == other.SourceBrowser &&
               SourceFile == other.SourceFile &&
               ImportRunId == other.ImportRunId &&
               Domain == other.Domain &&
               IsFavorite == other.IsFavorite &&
               IsArchived == other.IsArchived &&
               ArchivedAtUtc == other.ArchivedAtUtc &&
               LinkHealth == other.LinkHealth &&
               LinkHealthHttpStatus == other.LinkHealthHttpStatus &&
               LinkHealthError == other.LinkHealthError &&
               LinkHealthCheckedAtUtc == other.LinkHealthCheckedAtUtc &&
               IsDeleted == other.IsDeleted &&
               DeletedAtUtc == other.DeletedAtUtc &&
               DeletedBatchId == other.DeletedBatchId &&
               CreatedAtUtc == other.CreatedAtUtc &&
               ImportedAtUtc == other.ImportedAtUtc &&
               AnalysisStatus == other.AnalysisStatus &&
               AnalysisError == other.AnalysisError &&
               AnalyzedAtUtc == other.AnalyzedAtUtc &&
               AnalysisProviderName == other.AnalysisProviderName &&
               AnalysisModel == other.AnalysisModel &&
               IsGitHub == other.IsGitHub &&
               GitHubOwner == other.GitHubOwner &&
               GitHubRepo == other.GitHubRepo &&
               GitHubDescription == other.GitHubDescription &&
               GitHubStars == other.GitHubStars &&
               GitHubForks == other.GitHubForks &&
               GitHubLanguage == other.GitHubLanguage &&
               GitHubTopics.SequenceEqual(other.GitHubTopics) &&
               GitHubLanguages.SequenceEqual(other.GitHubLanguages) &&
               GitHubLicense == other.GitHubLicense &&
               GitHubHomepage == other.GitHubHomepage &&
               GitHubDefaultBranch == other.GitHubDefaultBranch &&
               GitHubHtmlUrl == other.GitHubHtmlUrl &&
               GitHubArchived == other.GitHubArchived &&
               GitHubSyncedAtUtc == other.GitHubSyncedAtUtc &&
               GitHubLatestReleaseTag == other.GitHubLatestReleaseTag &&
               GitHubLatestReleaseAtUtc == other.GitHubLatestReleaseAtUtc &&
               GitHubLatestTag == other.GitHubLatestTag &&
               GitHubLatestTagAtUtc == other.GitHubLatestTagAtUtc &&
               GitHubLatestCommitAtUtc == other.GitHubLatestCommitAtUtc &&
               GitHubLatestCommitSha == other.GitHubLatestCommitSha &&
               GitHubDmca == other.GitHubDmca &&
               Tags.SequenceEqual(other.Tags);
    }

    /// <summary>Creates an independent copy, used when work is handed to background analysis threads.</summary>
    public LinkRecord Clone() => new()
    {
        Id = Id,
        Url = Url,
        NormalizedUrl = NormalizedUrl,
        Title = Title,
        TitleCustomized = TitleCustomized,
        Description = Description,
        Summary = Summary,
        Category = Category,
        FolderId = FolderId,
        FolderPath = FolderPath,
        VirtualFolderIds = [.. VirtualFolderIds],
        VirtualFolderPaths = [.. VirtualFolderPaths],
        ReferenceCount = ReferenceCount,
        HasBaseReference = HasBaseReference,
        SortOrder = SortOrder,
        ManualOrder = ManualOrder,
        SourceBrowser = SourceBrowser,
        SourceFile = SourceFile,
        ImportRunId = ImportRunId,
        Domain = Domain,
        IsFavorite = IsFavorite,
        IsArchived = IsArchived,
        ArchivedAtUtc = ArchivedAtUtc,
        LinkHealth = LinkHealth,
        LinkHealthHttpStatus = LinkHealthHttpStatus,
        LinkHealthError = LinkHealthError,
        LinkHealthCheckedAtUtc = LinkHealthCheckedAtUtc,
        IsDeleted = IsDeleted,
        DeletedAtUtc = DeletedAtUtc,
        DeletedBatchId = DeletedBatchId,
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
        GitHubLanguages = [.. GitHubLanguages],
        GitHubTopics = [.. GitHubTopics],
        GitHubLicense = GitHubLicense,
        GitHubHomepage = GitHubHomepage,
        GitHubDefaultBranch = GitHubDefaultBranch,
        GitHubHtmlUrl = GitHubHtmlUrl,
        GitHubArchived = GitHubArchived,
        GitHubSyncedAtUtc = GitHubSyncedAtUtc,
        GitHubLatestReleaseTag = GitHubLatestReleaseTag,
        GitHubLatestReleaseAtUtc = GitHubLatestReleaseAtUtc,
        GitHubLatestTag = GitHubLatestTag,
        GitHubLatestTagAtUtc = GitHubLatestTagAtUtc,
        GitHubLatestCommitAtUtc = GitHubLatestCommitAtUtc,
        GitHubLatestCommitSha = GitHubLatestCommitSha,
        GitHubDmca = GitHubDmca,
        Tags = [.. Tags],
    };
}

/// <summary>Bytes of code detected for a single language by GitHub Linguist.</summary>
public sealed record GitHubLanguageShare(string Name, long Bytes);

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
    bool Archived,
    string LatestReleaseTag = "",
    DateTimeOffset? LatestReleaseAtUtc = null,
    string LatestTag = "",
    DateTimeOffset? LatestTagAtUtc = null,
    DateTimeOffset? LatestCommitAtUtc = null,
    string LatestCommitSha = "",
    IReadOnlyList<GitHubLanguageShare>? Languages = null)
{
    /// <summary>Non-null language breakdown, ordered by bytes descending.</summary>
    public IReadOnlyList<GitHubLanguageShare> LanguageShares => Languages ?? [];

    public GitHubRepoInfo WithActivity(GitHubRepoActivity activity) => this with
    {
        LatestReleaseTag = activity.LatestReleaseTag,
        LatestReleaseAtUtc = activity.LatestReleaseAtUtc,
        LatestTag = activity.LatestTag,
        LatestTagAtUtc = activity.LatestTagAtUtc,
        LatestCommitAtUtc = activity.LatestCommitAtUtc,
        LatestCommitSha = activity.LatestCommitSha,
    };
}

/// <summary>Best-effort latest release/tag and default-branch commit metadata for a GitHub repository.</summary>
public sealed record GitHubRepoActivity(
    string LatestReleaseTag = "",
    DateTimeOffset? LatestReleaseAtUtc = null,
    string LatestTag = "",
    DateTimeOffset? LatestTagAtUtc = null,
    DateTimeOffset? LatestCommitAtUtc = null,
    string LatestCommitSha = "");

public sealed record GitHubAccountInfo(string Login, string Name, int? RateLimitRemaining, int? RateLimitLimit);

/// <summary>
/// Identifiers for how a page snapshot was fetched. Values are stored as free-form strings so
/// newer fetch pipelines stay readable by older libraries and unknown future methods survive
/// round trips instead of being discarded.
/// </summary>
public static class PageFetchMethods
{
    public const string Http = "http";
    public const string Cdp = "cdp";
    public const int MaxLength = 32;

    /// <summary>
    /// Normalizes a stored fetch method. Empty/null values come from legacy snapshots created
    /// before methods were recorded and are treated as the original direct HTTP fetch.
    /// </summary>
    public static string Normalize(string? method)
    {
        if (string.IsNullOrWhiteSpace(method))
            return Http;
        var normalized = method.Trim().ToLowerInvariant();
        return normalized.Length <= MaxLength ? normalized : normalized[..MaxLength];
    }
}

public sealed record PageMetadata(string Title, string Description, string SiteName, string Excerpt, string Content = "")
{
    /// <summary>How this snapshot was obtained (see <see cref="PageFetchMethods"/>).</summary>
    public string FetchMethod { get; init; } = string.Empty;
}

public sealed record AnalysisResult(string Summary, IReadOnlyList<string> Tags, string Category);

public sealed record LlmProviderTestResult(bool Success, string Message, TimeSpan Elapsed, string Reply);

public sealed record AnalysisOutcome(
    string LinkId,
    string Summary,
    string Category,
    IReadOnlyList<string> Tags,
    bool GitHubSynced,
    string Warning,
    bool Skipped = false);

public sealed class SettingsModel
{
    public string Language { get; set; } = "zh-CN";
    public string Theme { get; set; } = "System";
    public string ActiveProviderId { get; set; } = string.Empty;
    public bool FetchPageMetadata { get; set; } = true;

    /// <summary>When plain page fetching fails or hits an anti-bot challenge, render via headless browser (CDP).</summary>
    public bool BrowserRenderFallback { get; set; } = true;

    public bool AutoAnalyzeAfterImport { get; set; }

    /// <summary>When true, newly added or imported links are selected and focused automatically.</summary>
    public bool FocusImportedLink { get; set; } = true;

    /// <summary>When true, use the system title bar; otherwise use the integrated header toolbar as the title bar.</summary>
    public bool UseNativeTitleBar { get; set; }

    /// <summary>Cross-platform library sync target kind: folder (local / mounted share) or smb.</summary>
    public string LibrarySyncKind { get; set; } = LibrarySyncTargetKinds.Folder;

    /// <summary>Folder path or SMB address used for library synchronization; kept local to this device.</summary>
    public string LibrarySyncPath { get; set; } = string.Empty;

    /// <summary>Optional SMB domain for direct Samba synchronization.</summary>
    public string LibrarySyncSmbDomain { get; set; } = string.Empty;

    /// <summary>Optional SMB username for direct Samba synchronization.</summary>
    public string LibrarySyncSmbUsername { get; set; } = string.Empty;

    /// <summary>Optional SMB password for direct Samba synchronization; encrypted at rest and excluded from config packs.</summary>
    public string LibrarySyncSmbPassword { get; set; } = string.Empty;

    /// <summary>Ids of normal folders collapsed in the sidebar; stored locally and not included in config packs.</summary>
    public List<string> CollapsedFolderIds { get; set; } = [];

    /// <summary>Ids of virtual folders collapsed in the sidebar; stored locally and not included in config packs.</summary>
    public List<string> CollapsedVirtualFolderIds { get; set; } = [];

    /// <summary>Whether the main-view subfolder card section is collapsed; stored locally.</summary>
    public bool MainSubfoldersCollapsed { get; set; }

    public string GitHubToken { get; set; } = string.Empty;

    /// <summary>Maximum number of concurrent LLM requests during batch analysis (1–8, default 3).</summary>
    public int AnalysisConcurrency { get; set; } = 3;

    /// <summary>Maximum number of concurrent GitHub API requests (1–8, default 1 = serial).</summary>
    public int GitHubConcurrency { get; set; } = 1;

    /// <summary>Master switch for the outbound proxy. When false every request connects directly.</summary>
    public bool ProxyEnabled { get; set; }

    /// <summary>Optional explicit proxy URL (http, https, socks5) used when <see cref="ProxyEnabled"/> is true.</summary>
    public string ProxyUrl { get; set; } = string.Empty;

    /// <summary>Proxy priority: always, prefer-proxy (fallback direct) or prefer-direct (fallback proxy).</summary>
    public string ProxyPriority { get; set; } = "prefer-proxy";

    /// <summary>When true, localhost and private LAN addresses bypass the explicit proxy.</summary>
    public bool ProxyBypassLocal { get; set; } = true;

    /// <summary>Optional extra instructions appended to the analysis system prompt.</summary>
    public string CustomAnalysisPrompt { get; set; } = string.Empty;

    /// <summary>Optional fixed category labels the model must choose from (empty = free-form).</summary>
    public List<string> AnalysisCategories { get; set; } = [];
}

public sealed class LlmProviderConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;

    /// <summary>Optional sampling temperature (0–2); null uses the model default.</summary>
    public double? Temperature { get; set; }

    /// <summary>Optional prompt size budget in tokens; null means no explicit limit.</summary>
    public int? ContextLength { get; set; }

    /// <summary>Optional number of links analysed concurrently for this provider; null uses 3.</summary>
    public int? Concurrency { get; set; }

    public LlmProviderConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        BaseUrl = BaseUrl,
        ApiKey = ApiKey,
        Model = Model,
        Temperature = Temperature,
        ContextLength = ContextLength,
        Concurrency = Concurrency,
    };
}

public sealed class ProviderStore
{
    public List<LlmProviderConfig> Providers { get; set; } = [];
}
