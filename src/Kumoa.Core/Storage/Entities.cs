using FreeSql.DataAnnotations;

namespace Kumoa.Core.Storage;

/// <summary>Marker implemented by entities whose rows are hidden instead of physically deleted.</summary>
public interface ISoftDelete
{
    bool IsDeleted { get; set; }
    DateTime? DeletedAtUtc { get; set; }
    string? DeletedBatchId { get; set; }
}

/// <summary>
/// FreeSql entity mapped to the <c>kumoa_link</c> table. Schema, indexes and migrations are
/// managed by FreeSql CodeFirst (<see cref="LinkRepository.InitializeAsync"/>).
/// </summary>
[Table(Name = "kumoa_link")]
[Index("idx_kumoa_link_normalized_url", "NormalizedUrl")]
[Index("idx_kumoa_link_imported_at", "ImportedAtUtc DESC")]
[Index("idx_kumoa_link_created_at", "CreatedAtUtc DESC")]
[Index("idx_kumoa_link_folder", "FolderPath")]
[Index("idx_kumoa_link_folder_id", "FolderId")]
[Index("idx_kumoa_link_sort_order", "SortOrder")]
[Index("idx_kumoa_link_status", "AnalysisStatus")]
[Index("uk_kumoa_link_active_url", "ActiveUrlKey", true)]
[Index("idx_kumoa_link_deleted", "IsDeleted")]
[Index("idx_kumoa_link_archived", "IsArchived")]
public sealed class LinkEntity : ISoftDelete
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string Url { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string NormalizedUrl { get; set; } = string.Empty;

    /// <summary>
    /// Equal to <see cref="NormalizedUrl"/> while the row is active and <c>NULL</c> after a soft
    /// delete. The unique index on this nullable column enforces one active link per URL while
    /// allowing any number of deleted rows with the same URL.
    /// </summary>
    [Column(StringLength = 4096, IsNullable = true)]
    public string? ActiveUrlKey { get; set; }

    [Column(StringLength = 1024, IsNullable = false)]
    public string Title { get; set; } = string.Empty;

    /// <summary>True when the user explicitly edited the title; automatic GitHub title cleanup must preserve it.</summary>
    [Column(IsNullable = true)]
    public bool? TitleCustomized { get; set; }

    [Column(IsNullable = false)]
    public string Description { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string Summary { get; set; } = string.Empty;

    [Column(StringLength = 96, IsNullable = false)]
    public string Category { get; set; } = string.Empty;

    /// <summary>Identifier of the row in <c>kumoa_folder</c>; nullable for databases upgraded from v1.2.</summary>
    [Column(StringLength = 32, IsNullable = true)]
    public string? FolderId { get; set; }

    [Column(StringLength = 512, IsNullable = false)]
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>
    /// Total reference count of active containers for this link: the normal folder / unfiled root
    /// reference plus one for every virtual folder membership. A shared link is kept while any
    /// reference remains and only moved to the trash when the last reference is released.
    /// </summary>
    public int? ReferenceCount { get; set; }

    /// <summary>
    /// Whether the link owns a normal-library reference (manual/imported link, or a synced link
    /// placed in a normal folder). Synced links that live only in virtual folders are false.
    /// </summary>
    public bool? HasBaseReference { get; set; }

    /// <summary>Original import order; nullable only so old databases can be upgraded in place.</summary>
    public int? SortOrder { get; set; }

    /// <summary>User-defined manual sort position (null falls back to <see cref="SortOrder"/>).</summary>
    public int? ManualOrder { get; set; }

    [Column(StringLength = 32, IsNullable = false)]
    public string SourceBrowser { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string SourceFile { get; set; } = string.Empty;

    /// <summary>Tracked import run that created this link; enables undoing an import run.</summary>
    [Column(StringLength = 32, IsNullable = true)]
    public string? ImportRunId { get; set; }

    [Column(StringLength = 256, IsNullable = false)]
    public string Domain { get; set; } = string.Empty;

    public bool IsFavorite { get; set; }
    public bool IsArchived { get; set; }
    public DateTime? ArchivedAtUtc { get; set; }

    // Link health check (link checker).
    public int LinkHealthStatus { get; set; }
    public int LinkHealthHttpStatus { get; set; }

    [Column(StringLength = 512, IsNullable = true)]
    public string? LinkHealthError { get; set; }

    public DateTime? LinkHealthCheckedAtUtc { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    [Column(StringLength = 32, IsNullable = true)]
    public string? DeletedBatchId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime ImportedAtUtc { get; set; }

    public int AnalysisStatus { get; set; }

    [Column(IsNullable = false)]
    public string AnalysisError { get; set; } = string.Empty;

    public DateTime? AnalyzedAtUtc { get; set; }

    [Column(StringLength = 128, IsNullable = false)]
    public string AnalysisProviderName { get; set; } = string.Empty;

    [Column(StringLength = 128, IsNullable = false)]
    public string AnalysisModel { get; set; } = string.Empty;

    public bool IsGitHub { get; set; }

    [Column(StringLength = 128, IsNullable = false)]
    public string GitHubOwner { get; set; } = string.Empty;

    [Column(StringLength = 256, IsNullable = false)]
    public string GitHubRepo { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string GitHubDescription { get; set; } = string.Empty;

    public int GitHubStars { get; set; }
    public int GitHubForks { get; set; }

    [Column(StringLength = 64, IsNullable = false)]
    public string GitHubLanguage { get; set; } = string.Empty;

    /// <summary>JSON array of language shares (name + bytes); nullable for old databases.</summary>
    [Column(StringLength = 4000, IsNullable = true)]
    public string? GitHubLanguagesJson { get; set; }

    /// <summary>JSON array of repository topics.</summary>
    [Column(IsNullable = false)]
    public string GitHubTopicsJson { get; set; } = "[]";

    [Column(StringLength = 64, IsNullable = false)]
    public string GitHubLicense { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string GitHubHomepage { get; set; } = string.Empty;

    [Column(StringLength = 128, IsNullable = false)]
    public string GitHubDefaultBranch { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string GitHubHtmlUrl { get; set; } = string.Empty;

    public bool GitHubArchived { get; set; }
    public DateTime? GitHubSyncedAtUtc { get; set; }

    [Column(StringLength = 128, IsNullable = true)]
    public string? GitHubLatestReleaseTag { get; set; }

    public DateTime? GitHubLatestReleaseAtUtc { get; set; }

    [Column(StringLength = 128, IsNullable = true)]
    public string? GitHubLatestTag { get; set; }

    public DateTime? GitHubLatestTagAtUtc { get; set; }

    public DateTime? GitHubLatestCommitAtUtc { get; set; }

    [Column(StringLength = 64, IsNullable = true)]
    public string? GitHubLatestCommitSha { get; set; }

    [Column(IsNullable = true)]
    public bool? GitHubDmca { get; set; }
}

/// <summary>
/// Hierarchical bookmark folder. <see cref="ParentId"/> is empty for top-level folders, and
/// <see cref="PathKey"/> gives a case-insensitive lookup key for merging imports.
/// </summary>
[Table(Name = "kumoa_folder")]
[Index("idx_kumoa_folder_path_key", "PathKey")]
[Index("idx_kumoa_folder_parent", "ParentId")]
[Index("idx_kumoa_folder_sort_order", "SortOrder")]
[Index("uk_kumoa_folder_active_path", "ActivePathKey", true)]
[Index("idx_kumoa_folder_deleted", "IsDeleted")]
public sealed class FolderEntity : ISoftDelete
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 32, IsNullable = false)]
    public string ParentId { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Full display path using " / " as separator.</summary>
    [Column(StringLength = 4096, IsNullable = false)]
    public string Path { get; set; } = string.Empty;

    /// <summary>Case-insensitive path key joined with a unit separator, used for import merging.</summary>
    [Column(StringLength = 4096, IsNullable = false)]
    public string PathKey { get; set; } = string.Empty;

    /// <summary>Equal to <see cref="PathKey"/> while active and <c>NULL</c> after a soft delete.</summary>
    [Column(StringLength = 4096, IsNullable = true)]
    public string? ActivePathKey { get; set; }

    public int Depth { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ImportedAtUtc { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    [Column(StringLength = 32, IsNullable = true)]
    public string? DeletedBatchId { get; set; }
}

/// <summary>Tag dictionary row. <see cref="NormalizedName"/> gives case-insensitive uniqueness.</summary>
[Table(Name = "kumoa_tag")]
[Index("uk_kumoa_tag_normalized_name", "NormalizedName", true)]
public sealed class TagEntity
{
    [Column(IsPrimary = true, IsIdentity = true)]
    public long Id { get; set; }

    [Column(StringLength = 64, IsNullable = false)]
    public string Name { get; set; } = string.Empty;

    [Column(StringLength = 64, IsNullable = false)]
    public string NormalizedName { get; set; } = string.Empty;
}

/// <summary>Many-to-many link/tag association, keeping track of which feature produced each tag.</summary>
[Table(Name = "kumoa_link_tag")]
[Index("idx_kumoa_link_tag_tag", "TagId")]
public sealed class LinkTagEntity
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string LinkId { get; set; } = string.Empty;

    [Column(IsPrimary = true)]
    public long TagId { get; set; }

    [Column(IsPrimary = true, StringLength = 16)]
    public string Source { get; set; } = string.Empty;
}

/// <summary>Append-only history of LLM analysis runs for a link (successful and failed).</summary>
[Table(Name = "kumoa_analysis_history")]
[Index("idx_kumoa_analysis_history_link", "LinkId")]
public sealed class AnalysisHistoryEntity
{
    [Column(IsPrimary = true, IsIdentity = true)]
    public long Id { get; set; }

    [Column(StringLength = 32, IsNullable = false)]
    public string LinkId { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public bool Succeeded { get; set; }

    [Column(StringLength = 128, IsNullable = false)]
    public string ProviderName { get; set; } = string.Empty;

    [Column(StringLength = 128, IsNullable = false)]
    public string Model { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string Summary { get; set; } = string.Empty;

    [Column(StringLength = 96, IsNullable = false)]
    public string Category { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string TagsJson { get; set; } = "[]";

    [Column(IsNullable = false)]
    public string Error { get; set; } = string.Empty;
}

/// <summary>Append-only history of fetched page metadata snapshots for a link.</summary>
[Table(Name = "kumoa_page_snapshot")]
[Index("idx_kumoa_page_snapshot_link", "LinkId")]
public sealed class PageSnapshotEntity
{
    [Column(IsPrimary = true, IsIdentity = true)]
    public long Id { get; set; }

    [Column(StringLength = 32, IsNullable = false)]
    public string LinkId { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string Url { get; set; } = string.Empty;

    [Column(StringLength = 1024, IsNullable = false)]
    public string Title { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string Description { get; set; } = string.Empty;

    [Column(StringLength = 256, IsNullable = false)]
    public string SiteName { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string Excerpt { get; set; } = string.Empty;

    /// <summary>Readable page text for offline reading; nullable for snapshots created before v1.5.</summary>
    [Column(IsNullable = true)]
    public string? Content { get; set; }

    /// <summary>Fetch pipeline id (http, cdp, ...); nullable so older databases stay compatible.</summary>
    [Column(StringLength = 32, IsNullable = true)]
    public string? FetchMethod { get; set; }

    public DateTime FetchedAtUtc { get; set; }
}

/// <summary>
/// A bookmark collection (browser export) tracked across repeated imports. The latest parsed
/// manifest is stored so the next import can be recognised as the same collection and diffed.
/// </summary>
[Table(Name = "kumoa_import_source")]
[Index("idx_kumoa_import_source_browser", "Browser")]
public sealed class ImportSourceEntity
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string Name { get; set; } = string.Empty;

    [Column(StringLength = 32, IsNullable = false)]
    public string Browser { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string SourceFile { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public DateTime LastImportedAtUtc { get; set; }
    public int ImportCount { get; set; }
    public int BookmarkCount { get; set; }
    public int FolderCount { get; set; }

    [Column(IsNullable = false)]
    public string LastManifestJson { get; set; } = "{}";
}

/// <summary>One recorded import run of a tracked collection together with its diff summary.</summary>
[Table(Name = "kumoa_import_run")]
[Index("idx_kumoa_import_run_source", "SourceId")]
public sealed class ImportRunEntity
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 32, IsNullable = false)]
    public string SourceId { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string SourceFile { get; set; } = string.Empty;

    [Column(StringLength = 32, IsNullable = false)]
    public string Browser { get; set; } = string.Empty;

    public DateTime ImportedAtUtc { get; set; }
    public int Total { get; set; }
    public int Added { get; set; }
    public int Skipped { get; set; }
    public int FoldersAdded { get; set; }
    public bool IsRecognizedSource { get; set; }

    /// <summary>Monotonic import number within the source (used to detect the latest active run).</summary>
    public int ImportIndex { get; set; }

    [Column(IsNullable = false)]
    public string DiffJson { get; set; } = "{}";

    /// <summary>When set, this import run was undone (its links were moved to the trash).</summary>
    public DateTime? UndoneAtUtc { get; set; }

    /// <summary>JSON array of folder ids created by this run, used to remove empty folders on undo.</summary>
    [Column(IsNullable = false)]
    public string CreatedFolderIdsJson { get; set; } = "[]";

    /// <summary>Serialized collection manifest before this run; restored when the latest run is undone.</summary>
    [Column(IsNullable = false)]
    public string PreviousManifestJson { get; set; } = "{}";
}

/// <summary>
/// A configured remote link-sync source (GitHub starred repositories or owned repositories).
/// Synced links are staged in <c>kumoa_sync_item</c> and never merged into the library automatically.
/// </summary>
[Table(Name = "kumoa_sync_source")]
[Index("idx_kumoa_sync_source_kind", "Kind")]
[Index("idx_kumoa_sync_source_deleted", "IsDeleted")]
public sealed class SyncSourceEntity : ISoftDelete
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 256, IsNullable = false)]
    public string Name { get; set; } = string.Empty;

    /// <summary>github-stars, github-repos, hellogithub-weekly or ruanyf-weekly.</summary>
    [Column(StringLength = 32, IsNullable = false)]
    public string Kind { get; set; } = string.Empty;

    /// <summary>GitHub login; empty means the configured GitHub token's account.</summary>
    [Column(StringLength = 128, IsNullable = true)]
    public string? Owner { get; set; }

    /// <summary>Folder path used when merging staged links into the library.</summary>
    [Column(StringLength = 512, IsNullable = true)]
    public string? TargetFolder { get; set; }

    /// <summary>manual or auto.</summary>
    [Column(StringLength = 16, IsNullable = true)]
    public string? SyncMode { get; set; }

    public int? IntervalHours { get; set; }
    public bool? IncludeForks { get; set; }

    /// <summary>Weekly sources only: keep only GitHub repository links. Nullable for old databases.</summary>
    public bool? OnlyGitHubRepos { get; set; }

    /// <summary>Weekly sources only: flat / year / month / issue. Nullable for old databases.</summary>
    [Column(StringLength = 16, IsNullable = true)]
    public string? FolderLayout { get; set; }

    public DateTime? LastAttemptAtUtc { get; set; }
    public DateTime? LastSyncAtUtc { get; set; }

    [Column(StringLength = 1024, IsNullable = true)]
    public string? LastSyncError { get; set; }

    public int? LastSyncNewCount { get; set; }
    public int? LastSyncRemovedCount { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    [Column(StringLength = 32, IsNullable = true)]
    public string? DeletedBatchId { get; set; }
}

/// <summary>
/// One staged link fetched from a sync source. The user browses these items and decides which
/// ones to merge into the main library; merging marks <see cref="MergedLinkId"/>.
/// </summary>
[Table(Name = "kumoa_sync_item")]
[Index("idx_kumoa_sync_item_source", "SourceId")]
[Index("idx_kumoa_sync_item_source_present", "SourceId,IsInSource")]
[Index("idx_kumoa_sync_item_deleted", "IsDeleted")]
public sealed class SyncItemEntity : ISoftDelete
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 32, IsNullable = false)]
    public string SourceId { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string Url { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string NormalizedUrl { get; set; } = string.Empty;

    [Column(StringLength = 1024, IsNullable = true)]
    public string? Title { get; set; }

    [Column(StringLength = 4000, IsNullable = true)]
    public string? Description { get; set; }

    [Column(StringLength = 512, IsNullable = true)]
    public string? FullName { get; set; }

    [Column(StringLength = 128, IsNullable = true)]
    public string? Owner { get; set; }

    [Column(StringLength = 256, IsNullable = true)]
    public string? RepoName { get; set; }

    public int? Stars { get; set; }
    public int? Forks { get; set; }

    [Column(StringLength = 64, IsNullable = true)]
    public string? Language { get; set; }

    [Column(StringLength = 2000, IsNullable = true)]
    public string? TopicsJson { get; set; }

    [Column(StringLength = 64, IsNullable = true)]
    public string? License { get; set; }

    [Column(StringLength = 512, IsNullable = true)]
    public string? Homepage { get; set; }

    [Column(StringLength = 128, IsNullable = true)]
    public string? DefaultBranch { get; set; }

    [Column(StringLength = 512, IsNullable = true)]
    public string? HtmlUrl { get; set; }

    public bool? Archived { get; set; }
    public bool? IsFork { get; set; }
    public bool? IsInSource { get; set; }
    public int? SortOrder { get; set; }

    [Column(StringLength = 256, IsNullable = true)]
    public string? IssueTitle { get; set; }

    public int? IssueNumber { get; set; }

    [Column(StringLength = 128, IsNullable = true)]
    public string? Section { get; set; }

    public int? IssueYear { get; set; }
    public int? IssueMonth { get; set; }

    public DateTime? StarredAtUtc { get; set; }
    public DateTime? RemoteUpdatedAtUtc { get; set; }
    public DateTime FirstSeenAtUtc { get; set; }
    public DateTime LastSeenAtUtc { get; set; }

    [Column(StringLength = 32, IsNullable = true)]
    public string? MergedLinkId { get; set; }

    public DateTime? MergedAtUtc { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    [Column(StringLength = 32, IsNullable = true)]
    public string? DeletedBatchId { get; set; }
}


/// <summary>
/// Hierarchical virtual folder. Virtual folders are kept separate from normal bookmark folders:
/// their links are shared references (reference counted) rather than exclusive memberships.
/// </summary>
[Table(Name = "kumoa_virtual_folder")]
[Index("idx_kumoa_virtual_folder_path_key", "PathKey")]
[Index("idx_kumoa_virtual_folder_parent", "ParentId")]
[Index("idx_kumoa_virtual_folder_sort_order", "SortOrder")]
[Index("uk_kumoa_virtual_folder_active_path", "ActivePathKey", true)]
[Index("idx_kumoa_virtual_folder_deleted", "IsDeleted")]
public sealed class VirtualFolderEntity : ISoftDelete
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 32, IsNullable = false)]
    public string ParentId { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Full display path using " / " as separator.</summary>
    [Column(StringLength = 4096, IsNullable = false)]
    public string Path { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string PathKey { get; set; } = string.Empty;

    /// <summary>Equal to <see cref="PathKey"/> while active and <c>NULL</c> after a soft delete.</summary>
    [Column(StringLength = 4096, IsNullable = true)]
    public string? ActivePathKey { get; set; }

    public int Depth { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ImportedAtUtc { get; set; }

    /// <summary>
    /// Whether links kept alive only by this virtual folder (and its descendants) also count toward
    /// library totals and the default AI analysis scope. Nullable so older databases upgrade in place.
    /// </summary>
    [Column(IsNullable = true)]
    public bool? IncludeInTotalsAndAnalysis { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    [Column(StringLength = 32, IsNullable = true)]
    public string? DeletedBatchId { get; set; }
}

/// <summary>
/// Reference-counted membership of a link in a virtual folder. Each membership carries its own
/// reference (at least 1, stored in <see cref="RefCount"/>) while the link row tracks the total
/// across the normal library reference and all virtual folder memberships.
/// </summary>
[Table(Name = "kumoa_virtual_folder_link")]
[Index("idx_kumoa_virtual_folder_link_link", "LinkId")]
[Index("idx_kumoa_virtual_folder_link_folder", "VirtualFolderId")]
public sealed class VirtualFolderLinkEntity
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string VirtualFolderId { get; set; } = string.Empty;

    [Column(IsPrimary = true, StringLength = 32)]
    public string LinkId { get; set; } = string.Empty;

    /// <summary>The virtual folder's own reference count for this link (minimum 1).</summary>
    public int? RefCount { get; set; }

    public DateTime AddedAtUtc { get; set; }
}
