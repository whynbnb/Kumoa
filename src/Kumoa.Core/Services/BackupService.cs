using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kumoa.Core.Exporting;
using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Services;

/// <summary>
/// Full library backups, Netscape HTML export and local time-slice snapshots.
/// Stored snapshots are gzip-compressed compact JSON (.json.gz) with default fields omitted and
/// lightweight .meta sidecars; exported backups/snapshots remain plain readable JSON using the
/// same structure, so any exported snapshot can be imported through the regular backup import.
/// Legacy uncompressed .json snapshots stay readable and are migrated in the background.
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

    // Stored snapshots are compressed JSON: indentation is dropped and unchanged default fields
    // are omitted, which makes routine full-library snapshots roughly ten times smaller.
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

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
    private readonly SemaphoreSlim _snapshotGate = new(1, 1);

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
        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ListSnapshotsCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    private async Task<IReadOnlyList<SnapshotInfo>> ListSnapshotsCoreAsync(CancellationToken ct)
    {
        if (!Directory.Exists(SnapshotsDirectory))
            return [];

        var result = new List<SnapshotInfo>();
        foreach (var path in EnumerateSnapshotFiles())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                var meta = await TryReadSnapshotMetaAsync(path, info, ct).ConfigureAwait(false);
                if (meta is null)
                {
                    // Legacy snapshot without a sidecar: parse once and cache lightweight metadata.
                    var backup = await ReadBackupAtPathAsync(path, ct).ConfigureAwait(false);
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
        bool hasToday;
        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            hasToday = await HasDailySnapshotTodayAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _snapshotGate.Release();
        }

        if (!hasToday)
            await CreateSafetySnapshotAsync(label, "auto-daily", ct).ConfigureAwait(false);
    }

    private async Task<bool> HasDailySnapshotTodayAsync(CancellationToken ct)
    {
        if (!Directory.Exists(SnapshotsDirectory))
            return false;
        var today = DateTimeOffset.Now.Date;
        foreach (var path in EnumerateSnapshotFiles())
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
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Ignore unreadable snapshots here; listing/restoring reports them separately.
            }
        }

        return false;
    }

    public async Task<LibraryBackup> ReadSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = ResolveSnapshotPath(snapshotId);
            if (!File.Exists(path))
                throw new FileNotFoundException("Snapshot not found.", path);
            return await ReadBackupAtPathAsync(path, ct).ConfigureAwait(false);
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    public async Task RestoreSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        var backup = await ReadSnapshotAsync(snapshotId, ct).ConfigureAwait(false);
        await _repository.RestoreLibraryAsync(backup, ct).ConfigureAwait(false);
    }

    public async Task DeleteSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var basePath = ResolveSnapshotBasePath(snapshotId);
            DeleteSnapshotFiles(basePath + ".json");
            DeleteSnapshotFiles(basePath + ".json.gz");
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    /// <summary>
    /// Converts snapshots written by older versions (plain, pretty-printed .json files) into the
    /// compressed .json.gz format. Safe to run in the background: each snapshot is replaced
    /// atomically and interrupted runs resume on the next launch.
    /// </summary>
    public async Task<int> MigrateLegacySnapshotsAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(SnapshotsDirectory))
            return 0;

        var legacy = Directory.EnumerateFiles(SnapshotsDirectory, "*.json")
            .Where(path => !path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var converted = 0;
        foreach (var path in legacy)
        {
            ct.ThrowIfCancellationRequested();
            await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!File.Exists(path))
                    continue;
                var compressedPath = path + ".gz";
                if (File.Exists(compressedPath))
                {
                    // A previous migration was interrupted after writing the compressed copy.
                    DeleteSnapshotFiles(path);
                    continue;
                }

                var backup = await ReadBackupAtPathAsync(path, ct).ConfigureAwait(false);
                await WriteSnapshotFileAsync(compressedPath, backup, ct).ConfigureAwait(false);
                var info = new FileInfo(compressedPath);
                await WriteSnapshotMetaAsync(compressedPath, new SnapshotMeta
                {
                    CreatedAtUtc = backup.CreatedAtUtc,
                    Label = backup.Label,
                    Kind = backup.Kind,
                    LinkCount = backup.Links.Count,
                    FolderCount = backup.Folders.Count,
                    FileLength = info.Length,
                }, ct).ConfigureAwait(false);
                DeleteSnapshotFiles(path);
                converted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Leave the legacy file intact when conversion fails.
            }
            finally
            {
                _snapshotGate.Release();
            }
        }

        return converted;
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
        backup.FormatVersion = CurrentFormatVersion;
        backup.AppVersion = _appVersion;
        backup.CreatedAtUtc = DateTimeOffset.UtcNow;
        backup.Label = label.Trim();
        backup.Kind = string.IsNullOrWhiteSpace(kind) ? "manual" : kind;

        var id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}"[..32];
        var path = Path.Combine(SnapshotsDirectory, id + ".json.gz");
        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(SnapshotsDirectory);
            await WriteSnapshotFileAsync(path, backup, ct).ConfigureAwait(false);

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
        finally
        {
            _snapshotGate.Release();
        }
    }

    private async Task PruneAutomaticSnapshotsAsync(CancellationToken ct)
    {
        if (!Directory.Exists(SnapshotsDirectory))
            return;

        var automatic = new List<(string Path, string Id, DateTimeOffset CreatedAtUtc)>();
        foreach (var path in EnumerateSnapshotFiles())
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
                    SnapshotIdFromPath(path),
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
        Id = SnapshotIdFromPath(path),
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
            await using var file = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            Stream stream = file;
            if (IsCompressedSnapshotPath(path))
                stream = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
            try
            {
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
            finally
            {
                if (!ReferenceEquals(stream, file))
                    await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }
    private string ResolveSnapshotBasePath(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId) ||
            snapshotId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            snapshotId.Contains(Path.DirectorySeparatorChar) ||
            snapshotId.Contains(Path.AltDirectorySeparatorChar) ||
            snapshotId.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid snapshot id.", nameof(snapshotId));
        }
        return Path.Combine(SnapshotsDirectory, snapshotId);
    }

    private string ResolveSnapshotPath(string snapshotId)
    {
        var basePath = ResolveSnapshotBasePath(snapshotId);
        var compressed = basePath + ".json.gz";
        if (File.Exists(compressed))
            return compressed;
        var plain = basePath + ".json";
        if (File.Exists(plain))
            return plain;
        return compressed;
    }

    private IEnumerable<string> EnumerateSnapshotFiles()
    {
        if (!Directory.Exists(SnapshotsDirectory))
            yield break;
        var files = Directory.EnumerateFiles(SnapshotsDirectory).ToList();
        var compressedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            if (path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
                compressedIds.Add(SnapshotIdFromPath(path));
        }

        foreach (var path in files)
        {
            if (path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase) ||
                (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                 !compressedIds.Contains(SnapshotIdFromPath(path))))
            {
                yield return path;
            }
        }
    }

    private static string SnapshotIdFromPath(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
            return name[..^".json.gz".Length];
        if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return name[..^".json".Length];
        return Path.GetFileNameWithoutExtension(path);
    }

    private static bool IsCompressedSnapshotPath(string path)
        => path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    private static async Task<LibraryBackup> ReadBackupAtPathAsync(string path, CancellationToken ct)
    {
        if (!IsCompressedSnapshotPath(path))
        {
            var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            return DeserializeBackup(json);
        }

        await using var file = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        LibraryBackup? backup;
        try
        {
            backup = await JsonSerializer.DeserializeAsync<LibraryBackup>(gzip, JsonOptions, ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The backup file is not valid JSON.", ex);
        }
        return ValidateBackup(backup);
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

        return ValidateBackup(backup);
    }

    private static LibraryBackup ValidateBackup(LibraryBackup? backup)
    {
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

    private static async Task WriteSnapshotFileAsync(string destinationPath, LibraryBackup backup, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("A destination path is required.", nameof(destinationPath));
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        var temporaryPath = destinationPath + ".tmp";
        try
        {
            await using (var file = new FileStream(
                             temporaryPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             64 * 1024,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var gzip = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: false))
            {
                await JsonSerializer.SerializeAsync(gzip, backup, SnapshotJsonOptions, ct).ConfigureAwait(false);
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
