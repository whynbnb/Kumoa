using Kumoa.Core.Models;
using System.Text;
using SMBLibrary;
using SMBLibrary.Client;

namespace Kumoa.Core.Services;

/// <summary>Machine-readable error codes raised by library synchronization.</summary>
public static class LibrarySyncErrorCodes
{
    public const string InvalidTarget = "SYNC_INVALID_TARGET";
    public const string FolderUnavailable = "SYNC_FOLDER_UNAVAILABLE";
    public const string SmbInvalidAddress = "SYNC_SMB_INVALID_ADDRESS";
    public const string SmbConnectFailed = "SYNC_SMB_CONNECT_FAILED";
    public const string SmbLoginFailed = "SYNC_SMB_LOGIN_FAILED";
    public const string SmbShareFailed = "SYNC_SMB_SHARE_FAILED";
    public const string SmbIoFailed = "SYNC_SMB_IO_FAILED";
    public const string MissingMarker = "SYNC_MISSING_MARKER";
    public const string MissingLibrary = "SYNC_MISSING_LIBRARY";
    public const string UnsupportedMarker = "SYNC_UNSUPPORTED_MARKER";
    public const string UnsupportedLibrary = "SYNC_UNSUPPORTED_LIBRARY";
    public const string CorruptLibrary = "SYNC_CORRUPT_LIBRARY";
}

public sealed class LibrarySyncException : Exception
{
    public LibrarySyncException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>File-level abstraction over a sync destination (local/mounted folder or direct SMB).</summary>
public interface ILibrarySyncTarget : IAsyncDisposable
{
    string DisplayLocation { get; }
    string Fingerprint { get; }
    Task EnsureReadyAsync(CancellationToken ct = default);
    Task<byte[]?> ReadFileAsync(string fileName, CancellationToken ct = default);
    Task WriteFileAsync(string fileName, byte[] content, CancellationToken ct = default);
}

public interface ILibrarySyncTargetFactory
{
    ILibrarySyncTarget Create(LibrarySyncTargetConfig config);
}

public sealed class LibrarySyncTargetFactory : ILibrarySyncTargetFactory
{
    public ILibrarySyncTarget Create(LibrarySyncTargetConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.IsConfigured)
            throw new LibrarySyncException(LibrarySyncErrorCodes.InvalidTarget, "Enter a sync folder path or SMB address.");
        return LibrarySyncTargetKinds.Normalize(config.Kind) == LibrarySyncTargetKinds.Smb
            ? new SmbLibrarySyncTarget(config)
            : new LocalFolderLibrarySyncTarget(config.Path);
    }
}

/// <summary>Local directory, mounted Samba/NFS share, cloud-synced folder or Windows UNC via OS file APIs.</summary>
public sealed class LocalFolderLibrarySyncTarget : ILibrarySyncTarget
{
    private readonly string _root;

    public LocalFolderLibrarySyncTarget(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new LibrarySyncException(LibrarySyncErrorCodes.InvalidTarget, "Enter a folder path.");
        try
        {
            _root = Path.GetFullPath(ExpandPath(path.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.InvalidTarget, $"Invalid folder path: {ex.Message}", ex);
        }
    }

    public string DisplayLocation => _root;

    public string Fingerprint
    {
        get
        {
            var normalized = _root.Replace('\\', '/').TrimEnd('/');
            if (OperatingSystem.IsWindows())
                normalized = normalized.ToLowerInvariant();
            return "folder:" + normalized;
        }
    }

    private static string ExpandPath(string path)
    {
        if (path == "~")
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        else if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        return Environment.ExpandEnvironmentVariables(path);
    }

    public Task EnsureReadyAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (File.Exists(_root))
                throw new LibrarySyncException(LibrarySyncErrorCodes.FolderUnavailable, "The sync path points to a file instead of a folder.");
            if (!Directory.Exists(_root))
            {
                // Never create local/mount-point paths automatically: an unmounted drive such as
                // /Volumes/<name>/... would otherwise be recreated as an empty folder on the root disk.
                throw new LibrarySyncException(
                    LibrarySyncErrorCodes.FolderUnavailable,
                    "The sync folder does not exist or the drive is not mounted. Mount or create it externally, then refresh and continue.");
            }
            return Task.CompletedTask;
        }
        catch (LibrarySyncException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.FolderUnavailable, $"Cannot access the sync folder: {ex.Message}", ex);
        }
    }

    public async Task<byte[]?> ReadFileAsync(string fileName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(_root))
        {
            throw new LibrarySyncException(
                LibrarySyncErrorCodes.FolderUnavailable,
                "The sync folder does not exist or the drive is not mounted. Mount or create it externally, then refresh and continue.");
        }
        var path = Path.Combine(_root, fileName);
        if (!File.Exists(path))
            return null;
        try
        {
            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.FolderUnavailable, $"Cannot read {fileName}: {ex.Message}", ex);
        }
    }

    public async Task WriteFileAsync(string fileName, byte[] content, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(_root))
        {
            throw new LibrarySyncException(
                LibrarySyncErrorCodes.FolderUnavailable,
                "The sync folder does not exist or the drive is not mounted. Mount or create it externally, then refresh and continue.");
        }
        var target = Path.Combine(_root, fileName);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, content, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.FolderUnavailable, $"Cannot write {fileName}: {ex.Message}", ex);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort cleanup of a partial temporary file.
            }
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Parsed location of an SMB / Samba share.</summary>
public sealed record SmbLocation(string Host, string Share, string BasePath, IReadOnlyList<string> BaseSegments);

public static class SmbAddressParser
{
    public static bool TryParse(string? address, out SmbLocation? location, out string error)
    {
        location = null;
        error = string.Empty;
        var raw = (address ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            error = "Enter an SMB address such as smb://server/share/Kumoa or \\\\server\\share\\Kumoa.";
            return false;
        }

        string host;
        var segments = new List<string>();
        if (raw.StartsWith("smb://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            {
                error = "The SMB address is not a valid URL.";
                return false;
            }
            if (!string.Equals(uri.Scheme, "smb", StringComparison.OrdinalIgnoreCase))
            {
                error = "The address must start with smb://.";
                return false;
            }
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                error = "Enter the SMB username and password in the separate fields instead of in the address.";
                return false;
            }
            if (uri.Port != -1 && uri.Port != 445)
            {
                error = "Only the standard SMB port 445 is supported.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                error = "The SMB address is missing the server name.";
                return false;
            }
            host = uri.Host;
            var path = Uri.UnescapeDataString(uri.AbsolutePath ?? string.Empty);
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
                segments.Add(part);
        }
        else if (raw.StartsWith("\\\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal))
        {
            var normalized = raw.Replace('/', '\\');
            foreach (var part in normalized[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                segments.Add(part);
            if (segments.Count == 0)
            {
                error = "The SMB address is missing the server name.";
                return false;
            }
            host = segments[0];
            segments.RemoveAt(0);
        }
        else
        {
            error = "Use smb://server/share/folder or \\\\server\\share\\folder for an SMB share.";
            return false;
        }

        if (segments.Count == 0)
        {
            error = "The SMB address is missing the share name.";
            return false;
        }
        var share = segments[0];
        segments.RemoveAt(0);
        if (segments.Any(s => s is "." or ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                                                     s.IndexOfAny(['/', '\\', ':']) >= 0))
        {
            error = "The SMB folder path contains an invalid segment.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(host) || host.IndexOfAny(['/', '\\', '\0']) >= 0)
        {
            error = "The SMB server name is invalid.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(share) || share.IndexOfAny(['/', '\\', '\0']) >= 0)
        {
            error = "The SMB share name is invalid.";
            return false;
        }

        location = new SmbLocation(host, share, string.Join('/', segments), segments);
        return true;
    }
}

/// <summary>Direct cross-platform SMB2/3 client target backed by SMBLibrary (no OS mount required).</summary>
public sealed class SmbLibrarySyncTarget : ILibrarySyncTarget
{
    private readonly LibrarySyncTargetConfig _config;
    private readonly SmbLocation _location;
    private SMB2Client? _client;
    private ISMBFileStore? _store;

    public SmbLibrarySyncTarget(LibrarySyncTargetConfig config)
    {
        _config = config;
        if (!SmbAddressParser.TryParse(config.Path, out var parsed, out var error) || parsed is null)
            throw new LibrarySyncException(LibrarySyncErrorCodes.SmbInvalidAddress, error);
        _location = parsed;
    }

    public string DisplayLocation
    {
        get
        {
            var path = string.IsNullOrWhiteSpace(_location.BasePath) ? string.Empty : "/" + _location.BasePath;
            return $"smb://{_location.Host}/{_location.Share}{path}";
        }
    }

    public string Fingerprint
    {
        get
        {
            var user = $"{_config.SmbDomain}\\{_config.SmbUsername}".ToLowerInvariant();
            var basePath = (string.IsNullOrWhiteSpace(_location.BasePath) ? string.Empty : "/" + _location.BasePath).ToLowerInvariant();
            return $"smb://{_location.Host.ToLowerInvariant()}/{_location.Share.ToLowerInvariant()}{basePath}|{user}";
        }
    }

    public async Task EnsureReadyAsync(CancellationToken ct = default)
    {
        await Task.Run(() => EnsureReadyCore(ct), ct).ConfigureAwait(false);
    }

    private void EnsureReadyCore(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_store is not null)
            return;

        try
        {
            var client = new SMB2Client();
            if (!client.Connect(_location.Host, SMBTransportType.DirectTCPTransport))
                throw new LibrarySyncException(LibrarySyncErrorCodes.SmbConnectFailed, $"Cannot connect to SMB server {_location.Host}.");
            var loginStatus = client.Login(_config.SmbDomain, _config.SmbUsername, _config.SmbPassword);
            if (loginStatus != NTStatus.STATUS_SUCCESS)
            {
                client.Disconnect();
                throw new LibrarySyncException(LibrarySyncErrorCodes.SmbLoginFailed, $"SMB login failed: {loginStatus}.");
            }
            var store = client.TreeConnect(_location.Share, out var treeStatus);
            if (store is null || treeStatus != NTStatus.STATUS_SUCCESS)
            {
                try { client.Logoff(); } catch (Exception) { }
                client.Disconnect();
                throw new LibrarySyncException(LibrarySyncErrorCodes.SmbShareFailed, $"Cannot open SMB share {_location.Share}: {treeStatus}.");
            }
            _client = client;
            _store = store;

            var current = string.Empty;
            foreach (var segment in _location.BaseSegments)
            {
                ct.ThrowIfCancellationRequested();
                current = current.Length == 0 ? segment : current + "\\" + segment;
                var status = store.CreateFile(
                    out var handle,
                    out _,
                    current,
                    AccessMask.GENERIC_READ | AccessMask.GENERIC_WRITE,
                    SMBLibrary.FileAttributes.Directory,
                    ShareAccess.Read | ShareAccess.Write,
                    CreateDisposition.FILE_OPEN_IF,
                    CreateOptions.FILE_DIRECTORY_FILE,
                    null);
                if (status == NTStatus.STATUS_SUCCESS && handle is not null)
                    store.CloseFile(handle);
                else if (status is not (NTStatus.STATUS_OBJECT_NAME_COLLISION or NTStatus.STATUS_OBJECT_NAME_EXISTS))
                    throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot create SMB folder {current}: {status}.");
            }
        }
        catch (LibrarySyncException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.SmbConnectFailed, $"SMB connection failed: {ex.Message}", ex);
        }
    }

    public async Task<byte[]?> ReadFileAsync(string fileName, CancellationToken ct = default)
    {
        return await Task.Run(() => ReadFileCore(fileName, ct), ct).ConfigureAwait(false);
    }

    private byte[]? ReadFileCore(string fileName, CancellationToken ct)
    {
        EnsureReadyCore(ct);
        var store = _store!;
        var path = RelativePath(fileName);
        var status = store.CreateFile(
            out var handle,
            out _,
            path,
            AccessMask.GENERIC_READ,
            SMBLibrary.FileAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write,
            CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_NON_DIRECTORY_FILE,
            null);
        if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND)
            return null;
        if (status != NTStatus.STATUS_SUCCESS || handle is null)
            throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot open SMB file {fileName}: {status}.");

        try
        {
            using var memory = new MemoryStream();
            long offset = 0;
            var chunkSize = (int)Math.Clamp(store.MaxReadSize, 1u, 1024u * 1024u);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var readStatus = store.ReadFile(out var data, handle, offset, chunkSize);
                if (readStatus == NTStatus.STATUS_END_OF_FILE)
                    break;
                if (readStatus != NTStatus.STATUS_SUCCESS)
                    throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot read SMB file {fileName}: {readStatus}.");
                if (data is null || data.Length == 0)
                    break;
                memory.Write(data, 0, data.Length);
                offset += data.Length;
            }
            return memory.ToArray();
        }
        finally
        {
            try { store.CloseFile(handle); } catch (Exception) { }
        }
    }

    public async Task WriteFileAsync(string fileName, byte[] content, CancellationToken ct = default)
    {
        await Task.Run(() => WriteFileCore(fileName, content, ct), ct).ConfigureAwait(false);
    }

    private void WriteFileCore(string fileName, byte[] content, CancellationToken ct)
    {
        EnsureReadyCore(ct);
        var store = _store!;
        var targetPath = RelativePath(fileName);
        var tempName = fileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var tempPath = RelativePath(tempName);
        var renamed = false;
        try
        {
            var createStatus = store.CreateFile(
                out var handle,
                out _,
                tempPath,
                AccessMask.GENERIC_WRITE | AccessMask.DELETE | AccessMask.SYNCHRONIZE,
                SMBLibrary.FileAttributes.Normal,
                ShareAccess.None,
                CreateDisposition.FILE_OVERWRITE_IF,
                CreateOptions.FILE_NON_DIRECTORY_FILE,
                null);
            if (createStatus != NTStatus.STATUS_SUCCESS || handle is null)
                throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot create SMB file {tempName}: {createStatus}.");

            try
            {
                long offset = 0;
                var maxWrite = (int)Math.Clamp(store.MaxWriteSize, 1u, 1024u * 1024u);
                while (offset < content.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    var length = (int)Math.Min(maxWrite, content.Length - offset);
                    var chunk = new byte[length];
                    Buffer.BlockCopy(content, (int)offset, chunk, 0, length);
                    var writeStatus = store.WriteFile(out var written, handle, offset, chunk);
                    if (writeStatus != NTStatus.STATUS_SUCCESS || written <= 0)
                        throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot write SMB file {fileName}: {writeStatus}.");
                    offset += written;
                }
                store.FlushFileBuffers(handle);
                var renameStatus = store.SetFileInformation(handle, new FileRenameInformationType2
                {
                    ReplaceIfExists = true,
                    RootDirectory = 0,
                    FileName = targetPath,
                });
                renamed = renameStatus == NTStatus.STATUS_SUCCESS;
            }
            finally
            {
                try { store.CloseFile(handle); } catch (Exception) { }
            }
        }
        catch (LibrarySyncException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot write SMB file {fileName}: {ex.Message}", ex);
        }

        if (!renamed)
            WriteDirect(store, targetPath, content, fileName, ct);

        // Best-effort cleanup when the server does not support atomic rename.
        if (!renamed)
            TryDelete(store, tempPath);
    }

    private static void WriteDirect(ISMBFileStore store, string path, byte[] content, string displayName, CancellationToken ct)
    {
        var status = store.CreateFile(
            out var handle,
            out _,
            path,
            AccessMask.GENERIC_WRITE,
            SMBLibrary.FileAttributes.Normal,
            ShareAccess.None,
            CreateDisposition.FILE_OVERWRITE_IF,
            CreateOptions.FILE_NON_DIRECTORY_FILE,
            null);
        if (status != NTStatus.STATUS_SUCCESS || handle is null)
            throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot overwrite SMB file {displayName}: {status}.");
        try
        {
            long offset = 0;
            var maxWrite = (int)Math.Clamp(store.MaxWriteSize, 1u, 1024u * 1024u);
            while (offset < content.Length)
            {
                ct.ThrowIfCancellationRequested();
                var length = (int)Math.Min(maxWrite, content.Length - offset);
                var chunk = new byte[length];
                Buffer.BlockCopy(content, (int)offset, chunk, 0, length);
                var writeStatus = store.WriteFile(out var written, handle, offset, chunk);
                if (writeStatus != NTStatus.STATUS_SUCCESS || written <= 0)
                    throw new LibrarySyncException(LibrarySyncErrorCodes.SmbIoFailed, $"Cannot write SMB file {displayName}: {writeStatus}.");
                offset += written;
            }
            store.FlushFileBuffers(handle);
        }
        finally
        {
            try { store.CloseFile(handle); } catch (Exception) { }
        }
    }

    private static void TryDelete(ISMBFileStore store, string path)
    {
        try
        {
            var status = store.CreateFile(
                out var handle,
                out _,
                path,
                AccessMask.DELETE,
                SMBLibrary.FileAttributes.Normal,
                ShareAccess.None,
                CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_DELETE_ON_CLOSE,
                null);
            if (status == NTStatus.STATUS_SUCCESS && handle is not null)
                store.CloseFile(handle);
        }
        catch (Exception)
        {
            // Best effort cleanup only.
        }
    }

    private string RelativePath(string fileName)
    {
        var builder = new StringBuilder();
        foreach (var segment in _location.BaseSegments)
        {
            if (builder.Length > 0)
                builder.Append('\\');
            builder.Append(segment);
        }
        if (builder.Length > 0)
            builder.Append('\\');
        builder.Append(fileName);
        return builder.ToString();
    }

    public ValueTask DisposeAsync()
    {
        try { _store?.Disconnect(); } catch (Exception) { }
        try { _client?.Logoff(); } catch (Exception) { }
        try { _client?.Disconnect(); } catch (Exception) { }
        _store = null;
        _client = null;
        return ValueTask.CompletedTask;
    }
}
