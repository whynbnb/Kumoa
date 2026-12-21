namespace Kumoa.Core.Models;

/// <summary>Supported shared-folder targets for cross-platform library synchronization.</summary>
public static class LibrarySyncTargetKinds
{
    /// <summary>A local folder, mounted network share (Samba / NFS / etc.) or any OS-accessible path.</summary>
    public const string Folder = "folder";

    /// <summary>A direct SMB / Samba share addressed as <c>smb://host/share/path</c> or <c>\\host\share\path</c>.</summary>
    public const string Smb = "smb";

    public static string Normalize(string? kind)
        => string.Equals((kind ?? string.Empty).Trim(), Smb, StringComparison.OrdinalIgnoreCase)
            ? Smb
            : Folder;

    public static bool IsValid(string? kind)
        => string.Equals((kind ?? string.Empty).Trim(), Folder, StringComparison.OrdinalIgnoreCase) ||
           string.Equals((kind ?? string.Empty).Trim(), Smb, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Runtime connection settings for one library sync target (password is only in memory).</summary>
public sealed record LibrarySyncTargetConfig(
    string Kind,
    string Path,
    string SmbDomain = "",
    string SmbUsername = "",
    string SmbPassword = "")
{
    public static LibrarySyncTargetConfig FromSettings(SettingsModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new LibrarySyncTargetConfig(
            LibrarySyncTargetKinds.Normalize(settings.LibrarySyncKind),
            (settings.LibrarySyncPath ?? string.Empty).Trim(),
            (settings.LibrarySyncSmbDomain ?? string.Empty).Trim(),
            (settings.LibrarySyncSmbUsername ?? string.Empty).Trim(),
            settings.LibrarySyncSmbPassword ?? string.Empty);
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Path);
}

/// <summary>
/// Version marker stored in the shared sync folder as <c>.kumoa-sync.json</c>. It is the flag used
/// to coordinate version synchronization: every write increments <see cref="SyncVersion"/>, and
/// the marker records the checksum, format versions and the device that published the library.
/// </summary>
public sealed class LibrarySyncMarker
{
    public int FormatVersion { get; set; } = 1;
    public int SyncVersion { get; set; }
    public int LibraryFormatVersion { get; set; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string LibraryFile { get; set; } = "kumoa-library.json.gz";
    public long LibraryBytes { get; set; }
    public string Checksum { get; set; } = string.Empty;
    public int LinkCount { get; set; }
    public int FolderCount { get; set; }
    public int VirtualFolderCount { get; set; }
}

/// <summary>Local sync bookkeeping stored next to the database (never in the shared folder).</summary>
public sealed class LibrarySyncState
{
    public int FormatVersion { get; set; } = 1;
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string TargetFingerprint { get; set; } = string.Empty;
    public int SyncVersion { get; set; }
    public string BaseFingerprint { get; set; } = string.Empty;
    public DateTimeOffset? LastSyncAtUtc { get; set; }
    public string LastAction { get; set; } = string.Empty;
    public int LastLinkCount { get; set; }
    public int LastFolderCount { get; set; }
    public int LastVirtualFolderCount { get; set; }
    public string LastRemoteDeviceName { get; set; } = string.Empty;
    public string LastError { get; set; } = string.Empty;
}

/// <summary>What a library sync run did.</summary>
public enum LibrarySyncAction
{
    UpToDate = 0,
    Initialized = 1,
    Pushed = 2,
    Pulled = 3,
    Merged = 4,
}

/// <summary>Counts of local-library changes produced by a sync or merge.</summary>
public sealed record LibrarySyncChanges(
    int LinksAdded = 0,
    int LinksUpdated = 0,
    int LinksRemoved = 0,
    int FoldersAdded = 0,
    int FoldersUpdated = 0,
    int FoldersRemoved = 0,
    int VirtualFoldersAdded = 0,
    int VirtualFoldersUpdated = 0,
    int VirtualFoldersRemoved = 0,
    int DuplicatesMerged = 0);

/// <summary>Outcome of one library synchronization.</summary>
public sealed record LibrarySyncResult(
    LibrarySyncAction Action,
    int SyncVersion,
    int LinkCount,
    int FolderCount,
    int VirtualFolderCount,
    LibrarySyncChanges Changes,
    int Conflicts,
    bool RestoredLocal,
    string RemoteDeviceName = "",
    DateTimeOffset? RemoteUpdatedAtUtc = null);

/// <summary>Probe result for testing a sync target without changing the library.</summary>
public sealed record LibrarySyncProbeResult(
    bool HasMarker,
    LibrarySyncMarker? Marker,
    int LocalLinkCount,
    int LocalFolderCount,
    bool LocalMatchesRemote);
