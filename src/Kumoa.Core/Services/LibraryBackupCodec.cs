using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Services;

/// <summary>
/// Serialization, canonical fingerprinting and compression helpers shared by library sync.
/// A canonical backup strips volatile envelope fields and derived link fields so two devices that
/// hold the same logical library always produce the same SHA-256 fingerprint.
/// </summary>
public static class LibraryBackupCodec
{
    public const int SupportedFormatVersion = 1;

    // Do not ignore default values here: LinkRecord has non-zero defaults (HasBaseReference = true,
    // ReferenceCount = 1), so omitting false/0 would silently change meanings after deserialization.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static byte[] EncodeCompressed(LibraryBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var canonical = CanonicalizeCore(backup, stripDerivedFields: false);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, canonical, JsonOptions);
        }
        return output.ToArray();
    }

    public static LibraryBackup DecodeCompressed(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            using var input = new MemoryStream(payload, writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            var backup = JsonSerializer.Deserialize<LibraryBackup>(output.ToArray(), JsonOptions)
                         ?? throw new InvalidDataException("The synchronized library file is empty.");
            if (backup.FormatVersion <= 0 || backup.FormatVersion > SupportedFormatVersion)
                throw new InvalidDataException($"Unsupported library format version: {backup.FormatVersion}.");
            backup.Folders ??= [];
            backup.Links ??= [];
            backup.VirtualFolders ??= [];
            backup.VirtualFolderLinks ??= [];
            return backup;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            if (ex is InvalidDataException)
                throw;
            throw new InvalidDataException("The synchronized library file is not valid.", ex);
        }
    }

    public static string ComputeFingerprint(LibraryBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var canonical = CanonicalizeCore(backup, stripDerivedFields: true);
        var json = JsonSerializer.SerializeToUtf8Bytes(canonical, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(json)).ToLowerInvariant();
    }

    public static LibraryBackup Clone(LibraryBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var json = JsonSerializer.SerializeToUtf8Bytes(backup, JsonOptions);
        return JsonSerializer.Deserialize<LibraryBackup>(json, JsonOptions) ?? new LibraryBackup();
    }

    public static string Sha256Hex(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static bool IsEmpty(LibraryBackup backup)
        => (backup.Links?.Count ?? 0) == 0 &&
           (backup.Folders?.Count ?? 0) == 0 &&
           (backup.VirtualFolders?.Count ?? 0) == 0;

    /// <summary>
    /// Returns a deterministic copy for fingerprinting: sorted collections, derived fields removed
    /// and tag/source lists normalized. The input backup is not modified.
    /// </summary>
    public static LibraryBackup Canonicalize(LibraryBackup backup)
        => CanonicalizeCore(backup, stripDerivedFields: true);

    private static LibraryBackup CanonicalizeCore(LibraryBackup backup, bool stripDerivedFields)
    {
        var result = new LibraryBackup
        {
            FormatVersion = SupportedFormatVersion,
            CreatedAtUtc = stripDerivedFields ? default : backup.CreatedAtUtc,
            AppVersion = stripDerivedFields ? string.Empty : backup.AppVersion ?? string.Empty,
            Label = stripDerivedFields ? string.Empty : backup.Label ?? string.Empty,
            Kind = stripDerivedFields ? string.Empty : backup.Kind ?? string.Empty,
        };

        result.Folders = (backup.Folders ?? [])
            .Where(f => !string.IsNullOrWhiteSpace(f.Id))
            .Select(f => new BackupFolder
            {
                Id = f.Id,
                ParentId = f.ParentId ?? string.Empty,
                Name = f.Name ?? string.Empty,
                SortOrder = f.SortOrder,
                Depth = f.Depth,
                ImportedAtUtc = f.ImportedAtUtc,
            })
            .OrderBy(f => f.Id, StringComparer.Ordinal)
            .ToList();

        result.VirtualFolders = (backup.VirtualFolders ?? [])
            .Where(f => !string.IsNullOrWhiteSpace(f.Id))
            .Select(f => new BackupVirtualFolder
            {
                Id = f.Id,
                ParentId = f.ParentId ?? string.Empty,
                Name = f.Name ?? string.Empty,
                SortOrder = f.SortOrder,
                Depth = f.Depth,
                ImportedAtUtc = f.ImportedAtUtc,
                IncludeInTotalsAndAnalysis = f.IncludeInTotalsAndAnalysis,
            })
            .OrderBy(f => f.Id, StringComparer.Ordinal)
            .ToList();

        result.VirtualFolderLinks = (backup.VirtualFolderLinks ?? [])
            .Where(m => !string.IsNullOrWhiteSpace(m.VirtualFolderId) && !string.IsNullOrWhiteSpace(m.LinkId))
            .Select(m => new BackupVirtualFolderLink
            {
                VirtualFolderId = m.VirtualFolderId,
                LinkId = m.LinkId,
                RefCount = Math.Max(1, m.RefCount),
                AddedAtUtc = m.AddedAtUtc,
            })
            .OrderBy(m => m.VirtualFolderId, StringComparer.Ordinal)
            .ThenBy(m => m.LinkId, StringComparer.Ordinal)
            .ToList();

        result.Links = (backup.Links ?? [])
            .Where(l => l?.Link is not null && !string.IsNullOrWhiteSpace(l.Link.Id))
            .Select(entry => CanonicalLink(entry, stripDerivedFields))
            .OrderBy(l => l.Link.Id, StringComparer.Ordinal)
            .ToList();

        return result;
    }

    private static BackupLink CanonicalLink(BackupLink source, bool stripDerivedFields)
    {
        var link = source.Link.Clone();
        link.VirtualFolderIds = [];
        link.VirtualFolderPaths = [];
        if (stripDerivedFields)
        {
            link.ReferenceCount = 0;
            link.FolderPath = string.Empty;
        }
        link.Tags = NormalizeTagNames(source.TagSources, link.Tags);
        link.GitHubTopics = [.. link.GitHubTopics.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ThenBy(t => t, StringComparer.Ordinal)];
        link.GitHubLanguages = [.. link.GitHubLanguages.OrderByDescending(l => l.Bytes).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)];

        var assignments = NormalizeTagAssignments(source.TagSources, link.Tags);
        return new BackupLink
        {
            Link = link,
            TagSources = assignments,
        };
    }

    public static List<BackupTagAssignment> NormalizeTagAssignments(
        IEnumerable<BackupTagAssignment>? source,
        IEnumerable<string>? fallbackTags)
    {
        var assignments = (source ?? [])
            .Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Tag))
            .Select(a => new BackupTagAssignment
            {
                Tag = a.Tag.Trim(),
                Source = NormalizeTagSource(a.Source),
            })
            .ToList();
        if (assignments.Count == 0)
        {
            assignments = (fallbackTags ?? [])
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => new BackupTagAssignment { Tag = t.Trim(), Source = TagSources.Manual })
                .ToList();
        }

        return assignments
            .GroupBy(a => $"{a.Source}\u001f{a.Tag.ToLowerInvariant()}", StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(a => a.Source, StringComparer.Ordinal)
            .ThenBy(a => a.Tag, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Tag, StringComparer.Ordinal)
            .ToList();
    }

    public static List<string> NormalizeTagNames(
        IEnumerable<BackupTagAssignment>? source,
        IEnumerable<string>? fallbackTags)
        => NormalizeTagAssignments(source, fallbackTags)
            .Select(a => a.Tag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t, StringComparer.Ordinal)
            .ToList();

    public static string NormalizeTagSource(string? source)
        => source is TagSources.Manual or TagSources.Llm or TagSources.GitHub or TagSources.Imported
            ? source
            : TagSources.Manual;

    public static string NormalizeUrlKey(string? url, string? normalizedUrl)
    {
        if (UrlNormalizer.TryNormalize(url, out var normalized, out _))
            return normalized;
        if (!string.IsNullOrWhiteSpace(normalizedUrl))
            return normalizedUrl.Trim().ToLowerInvariant();
        return (url ?? string.Empty).Trim().ToLowerInvariant();
    }
}
