using FreeSql.DataAnnotations;

namespace Kumoa.Core.Storage;

/// <summary>
/// FreeSql entity mapped to the <c>kumoa_link</c> table. Schema, indexes and migrations are
/// managed by FreeSql CodeFirst (<see cref="LinkRepository.InitializeAsync"/>).
/// </summary>
[Table(Name = "kumoa_link")]
[Index("idx_kumoa_link_normalized_url", "NormalizedUrl", true)]
[Index("idx_kumoa_link_imported_at", "ImportedAtUtc DESC")]
[Index("idx_kumoa_link_created_at", "CreatedAtUtc DESC")]
[Index("idx_kumoa_link_folder", "FolderPath")]
[Index("idx_kumoa_link_status", "AnalysisStatus")]
public sealed class LinkEntity
{
    [Column(IsPrimary = true, StringLength = 32)]
    public string Id { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string Url { get; set; } = string.Empty;

    [Column(StringLength = 4096, IsNullable = false)]
    public string NormalizedUrl { get; set; } = string.Empty;

    [Column(StringLength = 1024, IsNullable = false)]
    public string Title { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string Description { get; set; } = string.Empty;

    [Column(IsNullable = false)]
    public string Summary { get; set; } = string.Empty;

    [Column(StringLength = 96, IsNullable = false)]
    public string Category { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string FolderPath { get; set; } = string.Empty;

    [Column(StringLength = 32, IsNullable = false)]
    public string SourceBrowser { get; set; } = string.Empty;

    [Column(StringLength = 512, IsNullable = false)]
    public string SourceFile { get; set; } = string.Empty;

    [Column(StringLength = 256, IsNullable = false)]
    public string Domain { get; set; } = string.Empty;

    public bool IsFavorite { get; set; }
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
