using System.Text;
using System.Text.Json;
using Kumoa.Core.Configuration;
using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Services;

/// <summary>
/// Cross-platform library synchronization through a shared folder (local / mounted Samba / UNC) or
/// a direct SMB share. The shared folder holds a version marker (<c>.kumoa-sync.json</c>) and a
/// gzip-compressed full library (<c>kumoa-library.json.gz</c>). Each device keeps its last synced
/// base locally so pushes, pulls and three-way merges can be decided safely without data loss.
/// </summary>
public sealed class LibrarySyncService
{
    public const string MarkerFileName = ".kumoa-sync.json";
    public const string LibraryFileName = "kumoa-library.json.gz";
    public const int MarkerFormatVersion = 1;

    private static readonly JsonSerializerOptions MarkerJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions StateJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly AppPaths _paths;
    private readonly LinkRepository _repository;
    private readonly BackupService _backup;
    private readonly string _appVersion;
    private readonly ILibrarySyncTargetFactory _targetFactory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LibrarySyncService(
        AppPaths paths,
        LinkRepository repository,
        BackupService backup,
        string appVersion,
        ILibrarySyncTargetFactory? targetFactory = null)
    {
        _paths = paths;
        _repository = repository;
        _backup = backup;
        _appVersion = appVersion;
        _targetFactory = targetFactory ?? new LibrarySyncTargetFactory();
    }

    public string StatePath => _paths.LibrarySyncStatePath;
    public string BasePath => _paths.LibrarySyncBasePath;

    public async Task<LibrarySyncState> LoadStateAsync(CancellationToken ct = default)
    {
        LibrarySyncState? state = null;
        try
        {
            if (File.Exists(StatePath))
            {
                var json = await File.ReadAllTextAsync(StatePath, ct).ConfigureAwait(false);
                state = JsonSerializer.Deserialize<LibrarySyncState>(json, StateJsonOptions);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            state = null;
        }
        state ??= new LibrarySyncState();
        if (string.IsNullOrWhiteSpace(state.DeviceId))
            state.DeviceId = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(state.DeviceName))
            state.DeviceName = string.IsNullOrWhiteSpace(Environment.MachineName) ? "Kumoa" : Environment.MachineName;
        if (state.FormatVersion <= 0)
            state.FormatVersion = 1;
        return state;
    }

    /// <summary>Checks the target and reads its version marker without changing local or remote data.</summary>
    public async Task<LibrarySyncProbeResult> ProbeAsync(LibrarySyncTargetConfig config, CancellationToken ct = default)
    {
        var local = await _repository.ExportLibraryAsync(ct).ConfigureAwait(false);
        var localFingerprint = LibraryBackupCodec.ComputeFingerprint(local);
        var target = _targetFactory.Create(config);
        await using (target.ConfigureAwait(false))
        {
            await target.EnsureReadyAsync(ct).ConfigureAwait(false);
            var markerBytes = await target.ReadFileAsync(MarkerFileName, ct).ConfigureAwait(false);
            var libraryBytes = await target.ReadFileAsync(LibraryFileName, ct).ConfigureAwait(false);
            LibrarySyncProbeResult probe;
            if (markerBytes is null)
            {
                if (libraryBytes is not null)
                    throw new LibrarySyncException(
                        LibrarySyncErrorCodes.MissingMarker,
                        "The sync folder contains a library file without a version marker.");
                probe = new LibrarySyncProbeResult(false, null, local.Links.Count, local.Folders.Count, false);
            }
            else
            {
                var marker = ParseMarker(markerBytes);
                if (libraryBytes is null)
                    throw new LibrarySyncException(LibrarySyncErrorCodes.MissingLibrary, "The sync folder has a version marker but no library file.");
                VerifyPayload(marker, libraryBytes);
                var remote = DecodeLibrary(libraryBytes);
                var matches = string.Equals(localFingerprint, LibraryBackupCodec.ComputeFingerprint(remote), StringComparison.Ordinal);
                probe = new LibrarySyncProbeResult(true, marker, local.Links.Count, local.Folders.Count, matches);
            }

            // A successful probe (for example after externally mounting the target folder) clears
            // the previous failure so the status card reflects that the target is usable again.
            var state = await LoadStateAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(state.LastError))
            {
                state.LastError = string.Empty;
                await SaveStateAsync(state, ct).ConfigureAwait(false);
            }
            return probe;
        }
    }

    public async Task<LibrarySyncResult> SyncAsync(LibrarySyncTargetConfig config, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = await LoadStateAsync(ct).ConfigureAwait(false);
            var target = _targetFactory.Create(config);
            await using (target.ConfigureAwait(false))
            {
                try
                {
                    await target.EnsureReadyAsync(ct).ConfigureAwait(false);
                    return await SyncCoreAsync(target, state, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    state.LastError = ex.Message;
                    await TrySaveStateAsync(state).ConfigureAwait(false);
                    throw;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LibrarySyncResult> SyncCoreAsync(
        ILibrarySyncTarget target,
        LibrarySyncState state,
        CancellationToken ct)
    {
        var localBackup = await _repository.ExportLibraryAsync(ct).ConfigureAwait(false);
        var localFingerprint = LibraryBackupCodec.ComputeFingerprint(localBackup);
        var markerBytes = await target.ReadFileAsync(MarkerFileName, ct).ConfigureAwait(false);

        if (markerBytes is null)
        {
            var existingLibrary = await target.ReadFileAsync(LibraryFileName, ct).ConfigureAwait(false);
            if (existingLibrary is not null)
            {
                throw new LibrarySyncException(
                    LibrarySyncErrorCodes.MissingMarker,
                    "The sync folder contains a library file without a version marker; refusing to overwrite it.");
            }

            var payload = LibraryBackupCodec.EncodeCompressed(localBackup);
            var marker = BuildMarker(localBackup, payload, state, version: 1);
            await target.WriteFileAsync(LibraryFileName, payload, ct).ConfigureAwait(false);
            await target.WriteFileAsync(MarkerFileName, SerializeMarker(marker), ct).ConfigureAwait(false);
            await SaveBaseAsync(localBackup, ct).ConfigureAwait(false);
            UpdateStateSuccess(state, target, marker, LibrarySyncAction.Initialized, localFingerprint,
                localBackup.Links.Count, localBackup.Folders.Count, localBackup.VirtualFolders.Count, marker.DeviceName);
            await SaveStateAsync(state, ct).ConfigureAwait(false);
            return new LibrarySyncResult(
                LibrarySyncAction.Initialized,
                marker.SyncVersion,
                localBackup.Links.Count,
                localBackup.Folders.Count,
                localBackup.VirtualFolders.Count,
                new LibrarySyncChanges(),
                0,
                false,
                marker.DeviceName,
                marker.UpdatedAtUtc);
        }

        var remoteMarker = ParseMarker(markerBytes);
        var remoteBytes = await target.ReadFileAsync(LibraryFileName, ct).ConfigureAwait(false)
                          ?? throw new LibrarySyncException(LibrarySyncErrorCodes.MissingLibrary, "The sync folder has a version marker but no library file.");
        VerifyPayload(remoteMarker, remoteBytes);
        var remoteBackup = DecodeLibrary(remoteBytes);
        var remoteFingerprint = LibraryBackupCodec.ComputeFingerprint(remoteBackup);

        var sameTarget = string.Equals(state.TargetFingerprint, target.Fingerprint, StringComparison.Ordinal);
        var baseBackup = sameTarget && !string.IsNullOrEmpty(state.BaseFingerprint)
            ? await LoadBaseAsync(ct).ConfigureAwait(false)
            : null;
        if (baseBackup is not null &&
            !string.Equals(LibraryBackupCodec.ComputeFingerprint(baseBackup), state.BaseFingerprint, StringComparison.Ordinal))
        {
            // A corrupted or stale local base is ignored so the merge falls back to a safe union.
            baseBackup = null;
        }
        var hasBase = baseBackup is not null && sameTarget && !string.IsNullOrEmpty(state.BaseFingerprint);

        if (string.Equals(localFingerprint, remoteFingerprint, StringComparison.Ordinal))
        {
            await SaveBaseAsync(localBackup, ct).ConfigureAwait(false);
            UpdateStateSuccess(
                state,
                target,
                remoteMarker,
                LibrarySyncAction.UpToDate,
                localFingerprint,
                localBackup.Links.Count,
                localBackup.Folders.Count,
                localBackup.VirtualFolders.Count,
                remoteMarker.DeviceName);
            await SaveStateAsync(state, ct).ConfigureAwait(false);
            return new LibrarySyncResult(
                LibrarySyncAction.UpToDate,
                remoteMarker.SyncVersion,
                localBackup.Links.Count,
                localBackup.Folders.Count,
                localBackup.VirtualFolders.Count,
                new LibrarySyncChanges(),
                0,
                false,
                remoteMarker.DeviceName,
                remoteMarker.UpdatedAtUtc);
        }

        var localEmpty = LibraryBackupCodec.IsEmpty(localBackup);
        var remoteEmpty = LibraryBackupCodec.IsEmpty(remoteBackup);
        bool localChanged;
        bool remoteChanged;
        if (hasBase)
        {
            localChanged = !string.Equals(localFingerprint, state.BaseFingerprint, StringComparison.Ordinal);
            remoteChanged = !string.Equals(remoteFingerprint, state.BaseFingerprint, StringComparison.Ordinal);
            if (!localChanged && !remoteChanged)
            {
                localChanged = true;
                remoteChanged = true;
            }
        }
        else if (localEmpty && !remoteEmpty)
        {
            localChanged = false;
            remoteChanged = true;
        }
        else if (!localEmpty && remoteEmpty)
        {
            localChanged = true;
            remoteChanged = false;
        }
        else
        {
            localChanged = true;
            remoteChanged = true;
        }

        if (localChanged && !remoteChanged)
        {
            var nextVersion = NextVersion(remoteMarker.SyncVersion);
            var payload = LibraryBackupCodec.EncodeCompressed(localBackup);
            var newMarker = BuildMarker(localBackup, payload, state, nextVersion);
            await target.WriteFileAsync(LibraryFileName, payload, ct).ConfigureAwait(false);
            await target.WriteFileAsync(MarkerFileName, SerializeMarker(newMarker), ct).ConfigureAwait(false);
            await SaveBaseAsync(localBackup, ct).ConfigureAwait(false);
            UpdateStateSuccess(
                state,
                target,
                newMarker,
                LibrarySyncAction.Pushed,
                localFingerprint,
                localBackup.Links.Count,
                localBackup.Folders.Count,
                localBackup.VirtualFolders.Count,
                newMarker.DeviceName);
            await SaveStateAsync(state, ct).ConfigureAwait(false);
            return new LibrarySyncResult(
                LibrarySyncAction.Pushed,
                newMarker.SyncVersion,
                localBackup.Links.Count,
                localBackup.Folders.Count,
                localBackup.VirtualFolders.Count,
                new LibrarySyncChanges(),
                0,
                false,
                newMarker.DeviceName,
                newMarker.UpdatedAtUtc);
        }

        if (!localChanged && remoteChanged)
        {
            await _backup.CreateSafetySnapshotAsync(string.Empty, "auto-sync", ct).ConfigureAwait(false);
            await _repository.RestoreLibraryAsync(LibraryBackupCodec.Clone(remoteBackup), ct).ConfigureAwait(false);
            await SaveBaseAsync(remoteBackup, ct).ConfigureAwait(false);
            var changes = LibraryBackupMerge.ComputeChanges(localBackup, remoteBackup);
            UpdateStateSuccess(
                state,
                target,
                remoteMarker,
                LibrarySyncAction.Pulled,
                remoteFingerprint,
                remoteBackup.Links.Count,
                remoteBackup.Folders.Count,
                remoteBackup.VirtualFolders.Count,
                remoteMarker.DeviceName);
            await SaveStateAsync(state, ct).ConfigureAwait(false);
            return new LibrarySyncResult(
                LibrarySyncAction.Pulled,
                remoteMarker.SyncVersion,
                remoteBackup.Links.Count,
                remoteBackup.Folders.Count,
                remoteBackup.VirtualFolders.Count,
                changes,
                0,
                true,
                remoteMarker.DeviceName,
                remoteMarker.UpdatedAtUtc);
        }

        var mergeResult = LibraryBackupMerge.Merge(hasBase ? baseBackup : null, localBackup, remoteBackup);
        var merged = mergeResult.Backup;
        var mergedFingerprint = LibraryBackupCodec.ComputeFingerprint(merged);
        var localNeedsRestore = !string.Equals(mergedFingerprint, localFingerprint, StringComparison.Ordinal);
        var remoteNeedsWrite = !string.Equals(mergedFingerprint, remoteFingerprint, StringComparison.Ordinal);

        if (localNeedsRestore)
        {
            await _backup.CreateSafetySnapshotAsync(string.Empty, "auto-sync", ct).ConfigureAwait(false);
            await _repository.RestoreLibraryAsync(LibraryBackupCodec.Clone(merged), ct).ConfigureAwait(false);
        }

        var version = remoteMarker.SyncVersion;
        var remoteDeviceName = remoteMarker.DeviceName;
        var remoteUpdatedAt = remoteMarker.UpdatedAtUtc;
        if (remoteNeedsWrite)
        {
            version = NextVersion(remoteMarker.SyncVersion);
            var payload = LibraryBackupCodec.EncodeCompressed(merged);
            var newMarker = BuildMarker(merged, payload, state, version);
            await target.WriteFileAsync(LibraryFileName, payload, ct).ConfigureAwait(false);
            await target.WriteFileAsync(MarkerFileName, SerializeMarker(newMarker), ct).ConfigureAwait(false);
            remoteDeviceName = newMarker.DeviceName;
            remoteUpdatedAt = newMarker.UpdatedAtUtc;
        }

        await SaveBaseAsync(merged, ct).ConfigureAwait(false);
        var appliedChanges = localNeedsRestore
            ? LibraryBackupMerge.ComputeChanges(localBackup, merged, mergeResult.Changes.DuplicatesMerged)
            : new LibrarySyncChanges(DuplicatesMerged: mergeResult.Changes.DuplicatesMerged);
        UpdateStateSuccess(
            state,
            target,
            remoteNeedsWrite
                ? new LibrarySyncMarker
                {
                    SyncVersion = version,
                    UpdatedAtUtc = remoteUpdatedAt,
                    DeviceName = remoteDeviceName,
                }
                : remoteMarker,
            LibrarySyncAction.Merged,
            mergedFingerprint,
            merged.Links.Count,
            merged.Folders.Count,
            merged.VirtualFolders.Count,
            remoteDeviceName);
        state.SyncVersion = version;
        await SaveStateAsync(state, ct).ConfigureAwait(false);
        return new LibrarySyncResult(
            LibrarySyncAction.Merged,
            version,
            merged.Links.Count,
            merged.Folders.Count,
            merged.VirtualFolders.Count,
            appliedChanges,
            mergeResult.Conflicts,
            localNeedsRestore,
            remoteDeviceName,
            remoteUpdatedAt);
    }

    private static int NextVersion(int current)
    {
        if (current <= 0)
            return 1;
        if (current == int.MaxValue)
            throw new LibrarySyncException(LibrarySyncErrorCodes.UnsupportedMarker, "The sync version counter is exhausted.");
        return current + 1;
    }

    private LibrarySyncMarker BuildMarker(LibraryBackup backup, byte[] payload, LibrarySyncState state, int version) => new()
    {
        FormatVersion = MarkerFormatVersion,
        SyncVersion = version,
        LibraryFormatVersion = backup.FormatVersion <= 0 ? LibraryBackupCodec.SupportedFormatVersion : backup.FormatVersion,
        UpdatedAtUtc = DateTimeOffset.UtcNow,
        DeviceId = state.DeviceId,
        DeviceName = state.DeviceName,
        AppVersion = _appVersion,
        LibraryFile = LibraryFileName,
        LibraryBytes = payload.LongLength,
        Checksum = LibraryBackupCodec.Sha256Hex(payload),
        LinkCount = backup.Links?.Count ?? 0,
        FolderCount = backup.Folders?.Count ?? 0,
        VirtualFolderCount = backup.VirtualFolders?.Count ?? 0,
    };

    private static byte[] SerializeMarker(LibrarySyncMarker marker)
        => new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(marker, MarkerJsonOptions));

    private static LibrarySyncMarker ParseMarker(byte[] bytes)
    {
        LibrarySyncMarker? marker;
        try
        {
            if (bytes.Length > 1024 * 1024)
                throw new LibrarySyncException(LibrarySyncErrorCodes.UnsupportedMarker, "The sync marker file is too large.");
            marker = JsonSerializer.Deserialize<LibrarySyncMarker>(bytes, MarkerJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.UnsupportedMarker, "The sync marker file is not valid JSON.", ex);
        }
        if (marker is null)
            throw new LibrarySyncException(LibrarySyncErrorCodes.UnsupportedMarker, "The sync marker file is empty.");
        if (marker.FormatVersion <= 0 || marker.FormatVersion > MarkerFormatVersion)
            throw new LibrarySyncException(
                LibrarySyncErrorCodes.UnsupportedMarker,
                $"Unsupported sync marker version: {marker.FormatVersion}.");
        if (marker.LibraryFormatVersion <= 0 || marker.LibraryFormatVersion > LibraryBackupCodec.SupportedFormatVersion)
            throw new LibrarySyncException(
                LibrarySyncErrorCodes.UnsupportedLibrary,
                $"Unsupported library format version: {marker.LibraryFormatVersion}.");
        if (marker.SyncVersion <= 0)
            throw new LibrarySyncException(LibrarySyncErrorCodes.UnsupportedMarker, "The sync marker has no valid sync version.");
        if (!string.IsNullOrWhiteSpace(marker.LibraryFile) &&
            !string.Equals(marker.LibraryFile, LibraryFileName, StringComparison.Ordinal))
        {
            throw new LibrarySyncException(
                LibrarySyncErrorCodes.UnsupportedMarker,
                $"Unsupported library file name in sync marker: {marker.LibraryFile}.");
        }
        if (string.IsNullOrWhiteSpace(marker.Checksum))
            throw new LibrarySyncException(LibrarySyncErrorCodes.UnsupportedMarker, "The sync marker has no checksum.");
        return marker;
    }

    private static void VerifyPayload(LibrarySyncMarker marker, byte[] payload)
    {
        if (marker.LibraryBytes > 0 && marker.LibraryBytes != payload.LongLength)
            throw new LibrarySyncException(LibrarySyncErrorCodes.CorruptLibrary, "The synchronized library file size does not match the version marker.");
        var actual = LibraryBackupCodec.Sha256Hex(payload);
        if (!string.Equals(actual, marker.Checksum, StringComparison.OrdinalIgnoreCase))
            throw new LibrarySyncException(LibrarySyncErrorCodes.CorruptLibrary, "The synchronized library checksum does not match the version marker.");
    }

    private static LibraryBackup DecodeLibrary(byte[] payload)
    {
        try
        {
            return LibraryBackupCodec.DecodeCompressed(payload);
        }
        catch (InvalidDataException ex)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.CorruptLibrary, ex.Message, ex);
        }
    }

    private static void UpdateStateSuccess(
        LibrarySyncState state,
        ILibrarySyncTarget target,
        LibrarySyncMarker marker,
        LibrarySyncAction action,
        string baseFingerprint,
        int linkCount,
        int folderCount,
        int virtualFolderCount,
        string remoteDeviceName)
    {
        state.TargetFingerprint = target.Fingerprint;
        state.SyncVersion = marker.SyncVersion;
        state.BaseFingerprint = baseFingerprint;
        state.LastSyncAtUtc = DateTimeOffset.UtcNow;
        state.LastAction = action.ToString();
        state.LastLinkCount = linkCount;
        state.LastFolderCount = folderCount;
        state.LastVirtualFolderCount = virtualFolderCount;
        state.LastRemoteDeviceName = remoteDeviceName ?? string.Empty;
        state.LastError = string.Empty;
    }

    private async Task SaveStateAsync(LibrarySyncState state, CancellationToken ct)
    {
        Directory.CreateDirectory(_paths.SyncDirectory);
        var json = JsonSerializer.Serialize(state, StateJsonOptions);
        await WriteFileAtomicAsync(StatePath, new UTF8Encoding(false).GetBytes(json), ct).ConfigureAwait(false);
    }

    private async Task TrySaveStateAsync(LibrarySyncState state)
    {
        try
        {
            await SaveStateAsync(state, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preserve the original sync error.
        }
    }

    private async Task SaveBaseAsync(LibraryBackup backup, CancellationToken ct)
    {
        Directory.CreateDirectory(_paths.SyncDirectory);
        var payload = LibraryBackupCodec.EncodeCompressed(backup);
        await WriteFileAtomicAsync(BasePath, payload, ct).ConfigureAwait(false);
    }

    private async Task<LibraryBackup?> LoadBaseAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(BasePath))
                return null;
            var payload = await File.ReadAllBytesAsync(BasePath, ct).ConfigureAwait(false);
            return LibraryBackupCodec.DecodeCompressed(payload);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static async Task WriteFileAtomicAsync(string path, byte[] content, CancellationToken ct)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, content, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
            RestrictPermissions(path);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort cleanup.
            }
        }
    }

    private static void RestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Best effort only.
        }
    }
}
