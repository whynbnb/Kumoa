namespace Kumoa.Core.Models;

/// <summary>
/// Result of loading page/GitHub metadata and/or running an LLM analysis for a link that has not
/// been persisted yet (used by the add-link dialog to preview before importing).
/// </summary>
public sealed record ImportPreviewResult(
    LinkRecord Draft,
    PageMetadata? Page,
    GitHubRepoInfo? Repo,
    string ReadmeExcerpt,
    bool GitHubDmca,
    string Warning)
{
    public AnalysisResult? Analysis { get; init; }
    public string ProviderName { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public bool HasAnalysis => Analysis is not null;
    public bool HasLoadedContent => Page is not null || Repo is not null;
}
