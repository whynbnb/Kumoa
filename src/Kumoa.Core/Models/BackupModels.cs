namespace Kumoa.Core.Models;

/// <summary>
/// Complete portable copy of the bookmark library: folders (including empty ones, hierarchy and
/// sibling order), links with all metadata, and the per-source tag assignments.
/// </summary>
public sealed class LibraryBackup
{
    public int FormatVersion { get; set; } = 1;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string AppVersion { get; set; } = string.Empty;

    /// <summary>Optional label when the backup is stored locally as a time-slice snapshot.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>manual, export, auto-daily, auto-import, auto-delete or auto-restore.</summary>
    public string Kind { get; set; } = "manual";

    public List<BackupFolder> Folders { get; set; } = [];
    public List<BackupLink> Links { get; set; } = [];
}

public sealed class BackupFolder
{
    public string Id { get; set; } = string.Empty;
    public string ParentId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public int Depth { get; set; }
    public DateTimeOffset ImportedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BackupLink
{
    public LinkRecord Link { get; set; } = new();
    public List<BackupTagAssignment> TagSources { get; set; } = [];
}

public sealed class BackupTagAssignment
{
    public string Tag { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
}

public sealed class SnapshotInfo
{
    public string Id { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Kind { get; set; } = "manual";
    public int LinkCount { get; set; }
    public int FolderCount { get; set; }
    public long SizeBytes { get; set; }
    public string FilePath { get; set; } = string.Empty;
}
