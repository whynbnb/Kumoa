namespace Kumoa.Core.Models;

/// <summary>Category or folder selection that limits which links a cleanup run may modify.</summary>
public enum LinkCleanupScopeKind
{
    All,
    Pending,
    Favorites,
    GitHub,
    Broken,
    Archived,
    Folder,
    Unfiled,
}

/// <summary>Scope for a link cleanup run. Mirrors the library sidebar categories and folders.</summary>
public sealed record LinkCleanupScope(LinkCleanupScopeKind Kind, string Value = "");

public static class LinkCleanupScopes
{
    public static LinkCleanupScope All { get; } = new(LinkCleanupScopeKind.All);
    public static LinkCleanupScope Pending { get; } = new(LinkCleanupScopeKind.Pending);
    public static LinkCleanupScope Favorites { get; } = new(LinkCleanupScopeKind.Favorites);
    public static LinkCleanupScope GitHub { get; } = new(LinkCleanupScopeKind.GitHub);
    public static LinkCleanupScope Broken { get; } = new(LinkCleanupScopeKind.Broken);
    public static LinkCleanupScope Archived { get; } = new(LinkCleanupScopeKind.Archived);
    public static LinkCleanupScope Unfiled { get; } = new(LinkCleanupScopeKind.Unfiled);

    public static LinkCleanupScope Folder(string folderId) => new(LinkCleanupScopeKind.Folder, folderId ?? string.Empty);
}

/// <summary>A single link whose URL and/or title would change under a cleanup rule set.</summary>
public sealed record LinkCleanupChange(
    string LinkId,
    string Title,
    string OldUrl,
    string NewUrl,
    bool Conflict,
    string NewTitle)
{
    public bool HasTitleChange => !string.Equals(Title, NewTitle, StringComparison.Ordinal);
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
