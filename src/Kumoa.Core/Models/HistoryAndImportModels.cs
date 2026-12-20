namespace Kumoa.Core.Models;

/// <summary>Outcome of restoring links from the trash.</summary>
public sealed record RestoreLinksResult(int Restored, int Skipped);

/// <summary>Outcome of restoring a deleted folder (its batch and content).</summary>
public sealed record RestoreFolderResult(int FoldersRestored, int LinksRestored, int LinksSkipped);

/// <summary>Outcome of an explicit database compaction (permanent cleanup of trash and orphan tags).</summary>
public sealed record CompactResult(int LinksPurged, int FoldersPurged, int TagsPurged, long SizeBeforeBytes, long SizeAfterBytes);

/// <summary>One historical LLM analysis attempt for a link.</summary>
public sealed class AnalysisHistoryRecord
{
    public long Id { get; set; }
    public string LinkId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public bool Succeeded { get; set; }
    public string ProviderName { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public string Error { get; set; } = string.Empty;
}

/// <summary>One historical snapshot of the page metadata fetched for a link.</summary>
public sealed class PageSnapshotRecord
{
    public long Id { get; set; }
    public string LinkId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public string Excerpt { get; set; } = string.Empty;

    /// <summary>Readable page text captured for offline reading (may be empty for older snapshots).</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>How the page was fetched: http (direct), cdp (headless browser) or a future method id.</summary>
    public string FetchMethod { get; set; } = PageFetchMethods.Http;

    public DateTimeOffset FetchedAtUtc { get; set; }
}

/// <summary>Describes the bookmark export file being imported so it can be tracked as a collection.</summary>
public sealed class ImportSourceDescriptor
{
    public string Browser { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
}

/// <summary>A tracked bookmark collection.</summary>
public sealed class ImportSourceRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Browser { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset LastImportedAtUtc { get; set; }
    public int ImportCount { get; set; }
    public int BookmarkCount { get; set; }
    public int FolderCount { get; set; }
}

/// <summary>One recorded import run of a tracked collection.</summary>
public sealed class ImportRunRecord
{
    public string Id { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public string Browser { get; set; } = string.Empty;
    public DateTimeOffset ImportedAtUtc { get; set; }
    public int Total { get; set; }
    public int Added { get; set; }
    public int Skipped { get; set; }
    public int FoldersAdded { get; set; }
    public bool IsRecognizedSource { get; set; }
    public ImportDiff Diff { get; set; } = new();
    public DateTimeOffset? UndoneAtUtc { get; set; }
    public bool IsUndone => UndoneAtUtc is not null;
}

/// <summary>Outcome of undoing a tracked import run.</summary>
public sealed record UndoImportResult(int LinksRemoved, int FoldersRemoved, bool AlreadyUndone, bool SourceManifestRestored);

/// <summary>A bookmark that was added, removed, moved or renamed between two imports of a collection.</summary>
public sealed class ImportBookmarkChange
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string OldTitle { get; set; } = string.Empty;
    public string OldFolderPath { get; set; } = string.Empty;
    public string NewFolderPath { get; set; } = string.Empty;
}

/// <summary>A folder path change between two imports of a collection.</summary>
public sealed class ImportFolderChange
{
    public string OldPath { get; set; } = string.Empty;
    public string NewPath { get; set; } = string.Empty;
}

/// <summary>Human-readable diff between two imports of the same bookmark collection.</summary>
public sealed class ImportDiff
{
    public List<ImportBookmarkChange> Added { get; set; } = [];
    public List<ImportBookmarkChange> Removed { get; set; } = [];
    public List<ImportBookmarkChange> Moved { get; set; } = [];
    public List<ImportBookmarkChange> Renamed { get; set; } = [];
    public List<string> FoldersAdded { get; set; } = [];
    public List<string> FoldersRemoved { get; set; } = [];
    public List<ImportFolderChange> FoldersRenamed { get; set; } = [];
    public List<ImportFolderChange> FoldersMoved { get; set; } = [];

    public int TotalBookmarkChanges => Added.Count + Removed.Count + Moved.Count + Renamed.Count;
    public int TotalFolderChanges => FoldersAdded.Count + FoldersRemoved.Count + FoldersRenamed.Count + FoldersMoved.Count;
    public bool HasChanges => TotalBookmarkChanges > 0 || TotalFolderChanges > 0;
}
