using System.Text;
using System.Text.Json;
using Kumoa.Core.Exporting;
using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Services;

/// <summary>
/// Full library backups, Netscape HTML export and local time-slice snapshots.
/// Snapshot files use the same JSON format as exported backups, so any snapshot can be
/// copied elsewhere and later restored through the regular backup import.
/// </summary>
public sealed class BackupService
{
    public const int CurrentFormatVersion = 1;
    private const int MaxAutomaticSnapshots = 30;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly LinkRepository _repository;
    private readonly string _appVersion;

    public BackupService(LinkRepository repository, string snapshotsDirectory, string appVersion)
    {
        _repository = repository;
        SnapshotsDirectory = snapshotsDirectory;
        _appVersion = appVersion;
    }

    public string SnapshotsDirectory { get; }

    // ---------------------------------------------------------------------
    // Snapshots (time slices)
    // ---------------------------------------------------------------------

    public async Task<IReadOnlyList<SnapshotInfo>> ListSnapshotsAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(SnapshotsDirectory))
            return [];

        var result = new List<SnapshotInfo>();
        foreach (var path in Directory.EnumerateFiles(SnapshotsDirectory, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
                var backup = DeserializeBackup(json);
                var info = new FileInfo(path);
                result.Add(new SnapshotInfo
                {
                    Id = Path.GetFileNameWithoutExtension(path),
                    CreatedAtUtc = backup.CreatedAtUtc == default
                        ? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)
                        : backup.CreatedAtUtc,
                    Label = backup.Label,
                    Kind = backup.Kind,
                    LinkCount = backup.Links.Count,
                    FolderCount = backup.Folders.Count,
                    SizeBytes = info.Length,
                    FilePath = path,
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Ignore corrupt or partially written snapshot files when listing.
            }
        }

        return result
            .OrderByDescending(s => s.CreatedAtUtc)
            .ThenByDescending(s => s.Id, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<SnapshotInfo> CreateSnapshotAsync(string label, string kind, CancellationToken ct = default)
    {
        var backup = await BuildBackupAsync(ct).ConfigureAwait(false);
        return await SaveSnapshotAsync(backup, label, kind, ct).ConfigureAwait(false);
    }

    /// <summary>Creates a snapshot only when the library has content; used before imports/deletes/restores.</summary>
    public async Task<SnapshotInfo?> CreateSafetySnapshotAsync(string label, string kind, CancellationToken ct = default)
    {
        var backup = await BuildBackupAsync(ct).ConfigureAwait(false);
        if (backup.Links.Count == 0 && backup.Folders.Count == 0)
            return null;
        return await SaveSnapshotAsync(backup, label, kind, ct).ConfigureAwait(false);
    }

    public async Task EnsureDailySnapshotAsync(string label, CancellationToken ct = default)
    {
        var snapshots = await ListSnapshotsAsync(ct).ConfigureAwait(false);
        var today = DateTimeOffset.Now.Date;
        if (snapshots.Any(s => s.Kind == "auto-daily" && s.CreatedAtUtc.ToLocalTime().Date == today))
            return;
        await CreateSafetySnapshotAsync(label, "auto-daily", ct).ConfigureAwait(false);
    }

    public async Task<LibraryBackup> ReadSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        var path = ResolveSnapshotPath(snapshotId);
        if (!File.Exists(path))
            throw new FileNotFoundException("Snapshot not found.", path);
        var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return DeserializeBackup(json);
    }

    public async Task RestoreSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        var backup = await ReadSnapshotAsync(snapshotId, ct).ConfigureAwait(false);
        await _repository.RestoreLibraryAsync(backup, ct).ConfigureAwait(false);
    }

    public Task DeleteSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = ResolveSnapshotPath(snapshotId);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    public async Task ExportSnapshotAsync(string snapshotId, string destinationPath, CancellationToken ct = default)
    {
        var backup = await ReadSnapshotAsync(snapshotId, ct).ConfigureAwait(false);
        await WriteBackupFileAsync(destinationPath, backup, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Backups and exports
    // ---------------------------------------------------------------------

    public async Task<LibraryBackup> CreateBackupAsync(CancellationToken ct = default)
    {
        var backup = await BuildBackupAsync(ct).ConfigureAwait(false);
        backup.Kind = "export";
        backup.Label = string.Empty;
        return backup;
    }

    public async Task ExportBackupAsync(string destinationPath, CancellationToken ct = default)
    {
        var backup = await CreateBackupAsync(ct).ConfigureAwait(false);
        await WriteBackupFileAsync(destinationPath, backup, ct).ConfigureAwait(false);
    }

    public async Task<LibraryBackup> ReadBackupFileAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Backup file not found.", filePath);
        var json = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
        return DeserializeBackup(json);
    }

    public Task RestoreBackupAsync(LibraryBackup backup, CancellationToken ct = default)
        => _repository.RestoreLibraryAsync(backup, ct);

    public Task ExportLinksCsvAsync(string destinationPath, IReadOnlyList<LinkRecord> links, CancellationToken ct = default)
        => WriteTextFileAsync(destinationPath, LinkExporter.ToCsv(links), restrictPermissions: false, ct);

    public Task ExportLinksMarkdownAsync(string destinationPath, IReadOnlyList<LinkRecord> links, string title, string unfiledLabel, CancellationToken ct = default)
        => WriteTextFileAsync(destinationPath, LinkExporter.ToMarkdown(links, title, unfiledLabel), restrictPermissions: false, ct);

    public async Task ExportBookmarksHtmlAsync(string destinationPath, CancellationToken ct = default)
    {
        var links = await _repository.GetLinksAsync(ct).ConfigureAwait(false);
        var folders = await _repository.GetFoldersAsync(ct).ConfigureAwait(false);
        var html = BookmarkExporter.ToNetscapeHtml(links, folders);
        await WriteTextFileAsync(destinationPath, html, restrictPermissions: true, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private async Task<LibraryBackup> BuildBackupAsync(CancellationToken ct)
    {
        var backup = await _repository.ExportLibraryAsync(ct).ConfigureAwait(false);
        backup.FormatVersion = CurrentFormatVersion;
        backup.AppVersion = _appVersion;
        return backup;
    }

    private async Task<SnapshotInfo> SaveSnapshotAsync(LibraryBackup backup, string label, string kind, CancellationToken ct)
    {
        Directory.CreateDirectory(SnapshotsDirectory);
        backup.FormatVersion = CurrentFormatVersion;
        backup.AppVersion = _appVersion;
        backup.CreatedAtUtc = DateTimeOffset.UtcNow;
        backup.Label = label.Trim();
        backup.Kind = string.IsNullOrWhiteSpace(kind) ? "manual" : kind;

        var id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}"[..32];
        var path = Path.Combine(SnapshotsDirectory, id + ".json");
        await WriteBackupFileAsync(path, backup, ct).ConfigureAwait(false);
        await PruneAutomaticSnapshotsAsync(ct).ConfigureAwait(false);

        var info = new FileInfo(path);
        return new SnapshotInfo
        {
            Id = id,
            CreatedAtUtc = backup.CreatedAtUtc,
            Label = backup.Label,
            Kind = backup.Kind,
            LinkCount = backup.Links.Count,
            FolderCount = backup.Folders.Count,
            SizeBytes = info.Exists ? info.Length : 0,
            FilePath = path,
        };
    }

    private async Task PruneAutomaticSnapshotsAsync(CancellationToken ct)
    {
        var snapshots = await ListSnapshotsAsync(ct).ConfigureAwait(false);
        var automatic = snapshots
            .Where(s => s.Kind.StartsWith("auto-", StringComparison.Ordinal))
            .Skip(MaxAutomaticSnapshots)
            .ToList();
        foreach (var old in automatic)
        {
            try
            {
                if (File.Exists(old.FilePath))
                    File.Delete(old.FilePath);
            }
            catch (IOException)
            {
                // Pruning is best effort.
            }
        }
    }

    private string ResolveSnapshotPath(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId) ||
            snapshotId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            snapshotId.Contains(Path.DirectorySeparatorChar) ||
            snapshotId.Contains(Path.AltDirectorySeparatorChar) ||
            snapshotId.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid snapshot id.", nameof(snapshotId));
        }
        return Path.Combine(SnapshotsDirectory, snapshotId + ".json");
    }

    private static LibraryBackup DeserializeBackup(string json)
    {
        LibraryBackup? backup;
        try
        {
            backup = JsonSerializer.Deserialize<LibraryBackup>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The backup file is not valid JSON.", ex);
        }

        if (backup is null)
            throw new InvalidDataException("The backup file is empty.");
        if (backup.FormatVersion <= 0 || backup.FormatVersion > CurrentFormatVersion)
            throw new InvalidDataException($"Unsupported backup format version: {backup.FormatVersion}.");
        backup.Folders ??= [];
        backup.Links ??= [];
        foreach (var link in backup.Links)
        {
            link.Link ??= new LinkRecord();
            link.TagSources ??= [];
        }
        return backup;
    }

    private static Task WriteBackupFileAsync(string destinationPath, LibraryBackup backup, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(backup, JsonOptions);
        return WriteTextFileAsync(destinationPath, json, restrictPermissions: true, ct);
    }

    private static async Task WriteTextFileAsync(
        string destinationPath,
        string content,
        bool restrictPermissions,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("A destination path is required.", nameof(destinationPath));
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        var temporaryPath = destinationPath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), ct).ConfigureAwait(false);
        if (restrictPermissions && !OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
            }
        }
        File.Move(temporaryPath, destinationPath, overwrite: true);
    }
}
