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

    private static readonly JsonSerializerOptions MetaJsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class SnapshotMeta
    {
        public DateTimeOffset CreatedAtUtc { get; set; }
        public string Label { get; set; } = string.Empty;
        public string Kind { get; set; } = "manual";
        public int LinkCount { get; set; }
        public int FolderCount { get; set; }
        public long FileLength { get; set; }
    }

    private sealed class SnapshotHeader
    {
        public int FormatVersion { get; set; }
        public DateTimeOffset CreatedAtUtc { get; set; }
        public string AppVersion { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Kind { get; set; } = "manual";
    }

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
                var info = new FileInfo(path);
                var meta = await TryReadSnapshotMetaAsync(path, info, ct).ConfigureAwait(false);
                if (meta is null)
                {
                    // Legacy snapshot without a sidecar: parse once and cache lightweight metadata.
                    var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
                    var backup = DeserializeBackup(json);
                    meta = new SnapshotMeta
                    {
                        CreatedAtUtc = backup.CreatedAtUtc,
                        Label = backup.Label,
                        Kind = backup.Kind,
                        LinkCount = backup.Links.Count,
                        FolderCount = backup.Folders.Count,
                        FileLength = info.Length,
                    };
                    await WriteSnapshotMetaAsync(path, meta, ct).ConfigureAwait(false);
                }

                result.Add(ToSnapshotInfo(path, info, meta));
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
        if (Directory.Exists(SnapshotsDirectory))
        {
            var today = DateTimeOffset.Now.Date;
            foreach (var path in Directory.EnumerateFiles(SnapshotsDirectory, "*.json"))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path);
                    var meta = await TryReadSnapshotMetaAsync(path, info, ct).ConfigureAwait(false);
                    if (meta is null)
                    {
                        var header = await TryReadSnapshotHeaderAsync(path, info, ct).ConfigureAwait(false);
                        if (header is null)
                            continue;
                        meta = new SnapshotMeta
                        {
                            CreatedAtUtc = header.CreatedAtUtc,
                            Label = header.Label,
                            Kind = header.Kind,
                        };
                    }
                    var created = ResolveCreatedAt(meta.CreatedAtUtc, info);
                    if (string.Equals(meta.Kind, "auto-daily", StringComparison.Ordinal) &&
                        created.ToLocalTime().Date == today)
                    {
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    // Ignore unreadable snapshots here; listing/restoring reports them separately.
                }
            }
        }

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
        DeleteSnapshotFiles(path);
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

        var info = new FileInfo(path);
        var meta = new SnapshotMeta
        {
            CreatedAtUtc = backup.CreatedAtUtc,
            Label = backup.Label,
            Kind = backup.Kind,
            LinkCount = backup.Links.Count,
            FolderCount = backup.Folders.Count,
            FileLength = info.Exists ? info.Length : 0,
        };
        await WriteSnapshotMetaAsync(path, meta, ct).ConfigureAwait(false);
        await PruneAutomaticSnapshotsAsync(ct).ConfigureAwait(false);

        return ToSnapshotInfo(path, info, meta);
    }

    private async Task PruneAutomaticSnapshotsAsync(CancellationToken ct)
    {
        if (!Directory.Exists(SnapshotsDirectory))
            return;

        var automatic = new List<(string Path, string Id, DateTimeOffset CreatedAtUtc)>();
        foreach (var path in Directory.EnumerateFiles(SnapshotsDirectory, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                var meta = await TryReadSnapshotMetaAsync(path, info, ct).ConfigureAwait(false);
                if (meta is null)
                {
                    var header = await TryReadSnapshotHeaderAsync(path, info, ct).ConfigureAwait(false);
                    if (header is null)
                        continue;
                    meta = new SnapshotMeta
                    {
                        CreatedAtUtc = header.CreatedAtUtc,
                        Label = header.Label,
                        Kind = header.Kind,
                    };
                }

                if (!meta.Kind.StartsWith("auto-", StringComparison.Ordinal))
                    continue;
                automatic.Add((
                    path,
                    Path.GetFileNameWithoutExtension(path),
                    ResolveCreatedAt(meta.CreatedAtUtc, info)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Pruning is best effort.
            }
        }

        foreach (var old in automatic
                     .OrderByDescending(s => s.CreatedAtUtc)
                     .ThenByDescending(s => s.Id, StringComparer.Ordinal)
                     .Skip(MaxAutomaticSnapshots))
        {
            try
            {
                DeleteSnapshotFiles(old.Path);
            }
            catch (IOException)
            {
                // Pruning is best effort.
            }
            catch (UnauthorizedAccessException)
            {
                // Pruning is best effort.
            }
        }
    }

    private static DateTimeOffset ResolveCreatedAt(DateTimeOffset createdAtUtc, FileInfo info)
        => createdAtUtc == default
            ? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)
            : createdAtUtc;

    private static SnapshotInfo ToSnapshotInfo(string path, FileInfo info, SnapshotMeta meta) => new()
    {
        Id = Path.GetFileNameWithoutExtension(path),
        CreatedAtUtc = ResolveCreatedAt(meta.CreatedAtUtc, info),
        Label = meta.Label ?? string.Empty,
        Kind = string.IsNullOrWhiteSpace(meta.Kind) ? "manual" : meta.Kind,
        LinkCount = meta.LinkCount,
        FolderCount = meta.FolderCount,
        SizeBytes = info.Exists ? info.Length : 0,
        FilePath = path,
    };

    private static string SnapshotMetaPath(string snapshotPath) => snapshotPath + ".meta";

    private static void DeleteSnapshotFiles(string snapshotPath)
    {
        if (File.Exists(snapshotPath))
            File.Delete(snapshotPath);
        var metaPath = SnapshotMetaPath(snapshotPath);
        if (File.Exists(metaPath))
            File.Delete(metaPath);
    }

    private static async Task<SnapshotMeta?> TryReadSnapshotMetaAsync(string snapshotPath, FileInfo info, CancellationToken ct)
    {
        var metaPath = SnapshotMetaPath(snapshotPath);
        if (!File.Exists(metaPath))
            return null;
        try
        {
            var json = await File.ReadAllTextAsync(metaPath, ct).ConfigureAwait(false);
            var meta = JsonSerializer.Deserialize<SnapshotMeta>(json, MetaJsonOptions);
            if (meta is null || meta.FileLength != info.Length)
                return null;
            return meta;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task WriteSnapshotMetaAsync(string snapshotPath, SnapshotMeta meta, CancellationToken ct)
    {
        try
        {
            var metaPath = SnapshotMetaPath(snapshotPath);
            var temporaryPath = metaPath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(meta, MetaJsonOptions), new UTF8Encoding(false), ct).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                }
            }
            File.Move(temporaryPath, metaPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The sidecar is only a cache; the full snapshot remains authoritative.
        }
    }

    private static async Task<SnapshotHeader?> TryReadSnapshotHeaderAsync(string path, FileInfo info, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[8192];
            var read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read <= 0)
                return null;
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            var foldersMarker = text.IndexOf("\"folders\":", StringComparison.OrdinalIgnoreCase);
            string json;
            if (foldersMarker > 0)
            {
                json = text[..foldersMarker].TrimEnd();
                if (json.EndsWith(','))
                    json = json[..^1].TrimEnd();
                json += "}";
            }
            else
            {
                // Very small snapshot: the whole document fits in the prefix buffer.
                json = text;
            }

            return JsonSerializer.Deserialize<SnapshotHeader>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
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

    private static async Task WriteBackupFileAsync(string destinationPath, LibraryBackup backup, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("A destination path is required.", nameof(destinationPath));
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        var temporaryPath = destinationPath + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             64 * 1024,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await JsonSerializer.SerializeAsync(stream, backup, JsonOptions, ct).ConfigureAwait(false);
            }
            if (!OperatingSystem.IsWindows())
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
        catch
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            throw;
        }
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
