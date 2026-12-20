namespace Kumoa.Core.Models;

/// <summary>A single link whose URL, title and/or GitHub description would change under a cleanup rule set.</summary>
public sealed record LinkCleanupChange(
    string LinkId,
    string Title,
    string OldUrl,
    string NewUrl,
    bool Conflict,
    string NewTitle,
    string OldGitHubDescription = "",
    string NewGitHubDescription = "")
{
    public bool HasTitleChange => !string.Equals(Title, NewTitle, StringComparison.Ordinal);
    public bool HasDescriptionChange => !string.Equals(OldGitHubDescription, NewGitHubDescription, StringComparison.Ordinal);
}

/// <summary>Preview of all URL changes for the selected cleanup rules.</summary>
public sealed record LinkCleanupPreview(IReadOnlyList<LinkCleanupChange> Changes)
{
    public int TotalCount => Changes.Count;
    public int UpdateCount => Changes.Count(c => !c.Conflict);
    public int ConflictCount => Changes.Count(c => c.Conflict);
    public bool HasChanges => Changes.Count > 0;
}

/// <summary>Result of applying URL cleanup to the library.</summary>
public sealed record LinkCleanupApplyResult(int Updated, int SkippedConflicts);
