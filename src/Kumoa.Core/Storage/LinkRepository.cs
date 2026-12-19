using System.Text.Json;
using FreeSql;
using FreeSql.DataAnnotations;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Microsoft.Data.Sqlite;

namespace Kumoa.Core.Storage;

/// <summary>
/// FreeSql-backed storage for links, tags and analysis state.
/// Schema creation, migrations (CodeFirst.SyncStructure), indexes and CRUD all go through FreeSql.
/// </summary>
public sealed class LinkRepository
{
    private readonly string _databasePath;
    private readonly IFreeSql _fsql;

    // SQLite allows a single writer at a time. Serialising write operations keeps transactions
    // short and avoids "database is locked" errors when several analyses finish together.
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public LinkRepository(string databasePath)
    {
        _databasePath = databasePath;
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 30,
        }.ToString();

        _fsql = new FreeSqlBuilder()
            .UseConnectionString(DataType.Sqlite, connectionString)
            .UseAutoSyncStructure(false)
            .Build();
    }

    public string DatabasePath => _databasePath;

    /// <summary>Underlying FreeSql instance, exposed for migrations, sync and advanced queries.</summary>
    public IFreeSql Orm => _fsql;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        await RunWriteAsync(() =>
        {
            ct.ThrowIfCancellationRequested();

            // FreeSql CodeFirst compares entities/index attributes with the database and applies
            // any missing tables, columns or indexes automatically (no manual SQL migrations).
            _fsql.CodeFirst.SyncStructure(
                typeof(LinkEntity),
                typeof(TagEntity),
                typeof(LinkTagEntity),
                typeof(FolderEntity));

            // WAL is a persistent database setting, so one PRAGMA call is enough for all pooled connections.
            _fsql.Ado.ExecuteNonQuery("PRAGMA journal_mode = WAL;");

            // Crash recovery: nothing is actually running when the app starts.
            _fsql.Update<LinkEntity>()
                .Set(l => l.AnalysisStatus, (int)AnalysisStatus.New)
                .Set(l => l.AnalysisError, string.Empty)
                .Where(l => l.AnalysisStatus == (int)AnalysisStatus.Analyzing)
                .ExecuteAffrows();

            // Databases created before hierarchical folders existed only stored a FolderPath string.
            // Rebuild the folder tree from those paths so existing libraries keep working.
            BackfillLegacyFolders();
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Reads
    // ---------------------------------------------------------------------

    public async Task<IReadOnlyList<LinkRecord>> GetLinksAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<LinkEntity>()
            .OrderByDescending(l => l.ImportedAtUtc)
            .OrderByDescending(l => l.CreatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var linkTags = await _fsql.Select<LinkTagEntity>().ToListAsync(ct).ConfigureAwait(false);
        var tags = await _fsql.Select<TagEntity>().ToListAsync(ct).ConfigureAwait(false);
        var tagNames = tags.ToDictionary(t => t.Id, t => t.Name);

        var tagsByLink = linkTags
            .GroupBy(lt => lt.LinkId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(lt => tagNames.TryGetValue(lt.TagId, out var name) ? name : null)
                    .Where(name => name is not null)
                    .Select(name => name!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                StringComparer.Ordinal);

        return entities
            .Select(entity => ToRecord(entity, tagsByLink.TryGetValue(entity.Id, out var linkTagNames) ? linkTagNames : []))
            .ToList();
    }

    public async Task<LinkRecord?> GetLinkAsync(string id, CancellationToken ct = default)
    {
        var entity = await _fsql.Select<LinkEntity>()
            .Where(l => l.Id == id)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        if (entity is null)
            return null;

        var tagIds = (await _fsql.Select<LinkTagEntity>()
                .Where(lt => lt.LinkId == id)
                .ToListAsync(ct)
                .ConfigureAwait(false))
            .Select(lt => lt.TagId)
            .Distinct()
            .ToList();

        var tags = new List<string>();
        if (tagIds.Count > 0)
        {
            var tagEntities = await _fsql.Select<TagEntity>()
                .Where(t => tagIds.Contains(t.Id))
                .ToListAsync(ct)
                .ConfigureAwait(false);
            tags = tagEntities
                .Select(t => t.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return ToRecord(entity, tags);
    }

    public async Task<IReadOnlyList<FolderRecord>> GetFoldersAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<FolderEntity>()
            .OrderBy(f => f.ParentId)
            .OrderBy(f => f.SortOrder)
            .OrderBy(f => f.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities
            .Select(entity => new FolderRecord
            {
                Id = entity.Id,
                ParentId = entity.ParentId,
                Name = entity.Name,
                Path = entity.Path,
                Depth = entity.Depth,
                SortOrder = entity.SortOrder,
                ImportedAtUtc = FromDbDate(entity.ImportedAtUtc),
            })
            .ToList();
    }

    /// <summary>Creates a complete in-memory backup of the library, including empty folders and tag sources.</summary>
    public async Task<LibraryBackup> ExportLibraryAsync(CancellationToken ct = default)
    {
        var folderEntities = await _fsql.Select<FolderEntity>()
            .OrderBy(f => f.ParentId)
            .OrderBy(f => f.SortOrder)
            .OrderBy(f => f.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var linkEntities = await _fsql.Select<LinkEntity>()
            .OrderBy(l => l.SortOrder)
            .OrderBy(l => l.ImportedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var tagEntities = await _fsql.Select<TagEntity>().ToListAsync(ct).ConfigureAwait(false);
        var linkTagEntities = await _fsql.Select<LinkTagEntity>().ToListAsync(ct).ConfigureAwait(false);

        var tagNames = tagEntities.ToDictionary(t => t.Id, t => t.Name);
        var assignmentsByLink = linkTagEntities
            .GroupBy(lt => lt.LinkId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Where(lt => tagNames.ContainsKey(lt.TagId))
                    .Select(lt => new BackupTagAssignment
                    {
                        Tag = tagNames[lt.TagId],
                        Source = lt.Source,
                    })
                    .GroupBy(a => (a.Tag.ToLowerInvariant(), a.Source), TupleComparer)
                    .Select(g => g.First())
                    .OrderBy(a => a.Source, StringComparer.Ordinal)
                    .ThenBy(a => a.Tag, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                StringComparer.Ordinal);

        var backup = new LibraryBackup
        {
            FormatVersion = 1,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Kind = "export",
        };

        foreach (var entity in folderEntities)
        {
            backup.Folders.Add(new BackupFolder
            {
                Id = entity.Id,
                ParentId = entity.ParentId,
                Name = entity.Name,
                SortOrder = entity.SortOrder,
                Depth = entity.Depth,
                ImportedAtUtc = FromDbDate(entity.ImportedAtUtc),
            });
        }

        foreach (var entity in linkEntities)
        {
            var assignments = assignmentsByLink.TryGetValue(entity.Id, out var linkAssignments)
                ? linkAssignments
                : [];
            var unionTags = assignments
                .Select(a => a.Tag)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
            backup.Links.Add(new BackupLink
            {
                Link = ToRecord(entity, unionTags),
                TagSources = assignments,
            });
        }

        return backup;
    }

    /// <summary>Replaces the whole library with the contents of a backup inside one transaction.</summary>
    public async Task RestoreLibraryAsync(LibraryBackup backup, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        if (backup.FormatVersion <= 0 || backup.FormatVersion > 1)
            throw new InvalidDataException($"Unsupported backup format version: {backup.FormatVersion}.");

        var backupFolders = backup.Folders ?? [];
        var backupLinks = backup.Links ?? [];

        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                ct.ThrowIfCancellationRequested();

                _fsql.Delete<LinkTagEntity>().Where(lt => lt.LinkId != string.Empty).ExecuteAffrows();
                _fsql.Delete<LinkEntity>().Where(l => l.Id != string.Empty).ExecuteAffrows();
                _fsql.Delete<TagEntity>().Where(t => t.Id > 0).ExecuteAffrows();
                _fsql.Delete<FolderEntity>().Where(f => f.Id != string.Empty).ExecuteAffrows();

                var now = DateTime.UtcNow;
                var incoming = new Dictionary<string, BackupFolder>(StringComparer.Ordinal);
                foreach (var folder in backupFolders)
                {
                    if (string.IsNullOrWhiteSpace(folder.Id) || string.IsNullOrWhiteSpace(folder.Name))
                        continue;
                    incoming[folder.Id] = folder;
                }

                var resolved = new Dictionary<string, FolderEntity>(StringComparer.Ordinal);
                var resolving = new HashSet<string>(StringComparer.Ordinal);
                var usedPathKeys = new HashSet<string>(StringComparer.Ordinal);

                FolderEntity Resolve(string id)
                {
                    if (resolved.TryGetValue(id, out var existing))
                        return existing;
                    if (!resolving.Add(id))
                        throw new InvalidDataException("The backup contains a folder cycle.");
                    var source = incoming[id];
                    var parent = incoming.TryGetValue(source.ParentId, out var parentSource) && parentSource.Id != source.Id
                        ? Resolve(parentSource.Id)
                        : null;
                    // Rebuild segments from the parent chain rather than splitting the display path so
                    // folder names containing " / " stay intact.
                    var segments = parent is null
                        ? new List<string> { source.Name.Trim() }
                        : [.. ResolveSegments(parent), source.Name.Trim()];
                    var path = FolderPaths.ToDisplay(segments);
                    var key = FolderPaths.ToKey(segments);
                    if (!usedPathKeys.Add(key))
                        throw new InvalidDataException($"The backup contains duplicate folder path: {path}");
                    var importedAt = source.ImportedAtUtc == default ? now : ToDbDate(source.ImportedAtUtc);
                    var entity = new FolderEntity
                    {
                        Id = source.Id,
                        ParentId = parent?.Id ?? string.Empty,
                        Name = source.Name.Trim(),
                        Path = path,
                        PathKey = key,
                        Depth = segments.Count - 1,
                        SortOrder = source.SortOrder,
                        CreatedAtUtc = importedAt,
                        ImportedAtUtc = importedAt,
                    };
                    resolved[id] = entity;
                    resolving.Remove(id);
                    return entity;
                }

                List<string> ResolveSegments(FolderEntity entity)
                {
                    var segments = new List<string> { entity.Name };
                    var parentId = entity.ParentId;
                    var visited = new HashSet<string>(StringComparer.Ordinal) { entity.Id };
                    while (!string.IsNullOrEmpty(parentId))
                    {
                        if (!visited.Add(parentId) || !resolved.TryGetValue(parentId, out var parent))
                            break;
                        segments.Insert(0, parent.Name);
                        parentId = parent.ParentId;
                    }
                    return segments;
                }

                foreach (var folder in incoming.Values.OrderBy(f => f.Depth).ThenBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.Ordinal))
                    Resolve(folder.Id);

                foreach (var entity in resolved.Values
                             .OrderBy(f => f.Depth)
                             .ThenBy(f => f.SortOrder)
                             .ThenBy(f => f.Name, StringComparer.Ordinal))
                {
                    _fsql.Insert(entity).ExecuteAffrows();
                }

                var foldersByPathKey = resolved.Values.ToDictionary(f => f.PathKey, f => f, StringComparer.Ordinal);
                var seenLinkIds = new HashSet<string>(StringComparer.Ordinal);

                foreach (var backupLink in backupLinks)
                {
                    ct.ThrowIfCancellationRequested();
                    var source = backupLink.Link;
                    if (source is null)
                        continue;
                    if (!UrlNormalizer.TryNormalize(source.Url, out var normalized, out var uri) || uri is null)
                        continue;

                    source.Id = string.IsNullOrWhiteSpace(source.Id) || !seenLinkIds.Add(source.Id)
                        ? Guid.NewGuid().ToString("N")
                        : source.Id;
                    if (!seenLinkIds.Contains(source.Id))
                        seenLinkIds.Add(source.Id);
                    source.Url = uri.ToString();
                    source.NormalizedUrl = normalized;
                    source.Domain = string.IsNullOrWhiteSpace(source.Domain) ? UrlNormalizer.GetDomain(source.Url) : source.Domain;
                    if (source.AnalysisStatus == AnalysisStatus.Analyzing)
                        source.AnalysisStatus = AnalysisStatus.New;

                    FolderEntity? folder = null;
                    if (!string.IsNullOrWhiteSpace(source.FolderId))
                        resolved.TryGetValue(source.FolderId, out folder);
                    if (folder is null && !string.IsNullOrWhiteSpace(source.FolderPath))
                    {
                        var key = FolderPaths.ToKey(FolderPaths.FromLegacyPath(source.FolderPath));
                        foldersByPathKey.TryGetValue(key, out folder);
                    }
                    source.FolderId = folder?.Id ?? string.Empty;
                    source.FolderPath = folder?.Path ?? string.Empty;

                    _fsql.Insert(ToEntity(source)).ExecuteAffrows();

                    var assignments = (backupLink.TagSources ?? [])
                        .Where(a => !string.IsNullOrWhiteSpace(a.Tag))
                        .Select(a => new BackupTagAssignment
                        {
                            Tag = a.Tag.Trim(),
                            Source = NormalizeTagSource(a.Source),
                        })
                        .ToList();
                    if (assignments.Count == 0 && source.Tags.Count > 0)
                    {
                        assignments = source.Tags
                            .Where(t => !string.IsNullOrWhiteSpace(t))
                            .Select(t => new BackupTagAssignment { Tag = t.Trim(), Source = TagSources.Manual })
                            .ToList();
                    }

                    var seenAssignments = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var assignment in assignments)
                    {
                        var tag = TagNormalizer.Normalize([assignment.Tag]).FirstOrDefault();
                        if (string.IsNullOrWhiteSpace(tag))
                            continue;
                        if (!seenAssignments.Add($"{assignment.Source}{tag.ToLowerInvariant()}"))
                            continue;
                        var tagId = EnsureTagId(tag);
                        _fsql.Insert(new LinkTagEntity { LinkId = source.Id, TagId = tagId, Source = assignment.Source })
                            .ExecuteAffrows();
                    }
                }
            });
        }, ct).ConfigureAwait(false);
    }

    private static string NormalizeTagSource(string? source)
        => source is TagSources.Manual or TagSources.Llm or TagSources.GitHub or TagSources.Imported
            ? source
            : TagSources.Manual;

    private static readonly IEqualityComparer<(string, string)> TupleComparer =
        new TupleStringIgnoreCaseComparer();

    private sealed class TupleStringIgnoreCaseComparer : IEqualityComparer<(string Key, string Source)>
    {
        public bool Equals((string Key, string Source) x, (string Key, string Source) y)
            => string.Equals(x.Key, y.Key, StringComparison.Ordinal) &&
               string.Equals(x.Source, y.Source, StringComparison.Ordinal);

        public int GetHashCode((string Key, string Source) obj)
            => HashCode.Combine(obj.Key, obj.Source);
    }

    // ---------------------------------------------------------------------
    // Folder management (create / rename / move / delete)
    // ---------------------------------------------------------------------

    public async Task<FolderRecord> AddFolderAsync(string? parentId, string name, CancellationToken ct = default)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("A folder name is required.", nameof(name));

        return await RunWriteAsync(() =>
        {
            FolderRecord? result = null;
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<FolderEntity>().ToList();
                var byId = entities.ToDictionary(f => f.Id, StringComparer.Ordinal);
                FolderEntity? parent = null;
                if (!string.IsNullOrEmpty(parentId))
                {
                    if (!byId.TryGetValue(parentId, out parent))
                        throw new InvalidOperationException("FOLDER_NOT_FOUND");
                }

                var parentSegments = parent is null ? [] : BuildFolderSegments(parent, byId);
                var segments = new List<string>(parentSegments) { trimmed };
                var key = FolderPaths.ToKey(segments);
                if (entities.Any(f => string.Equals(f.PathKey, key, StringComparison.Ordinal)))
                    throw new InvalidOperationException("DUPLICATE_FOLDER");

                var parentKey = parent?.Id ?? string.Empty;
                var siblings = entities.Where(f => string.Equals(f.ParentId, parentKey, StringComparison.Ordinal)).ToList();
                var order = siblings.Count == 0 ? 0 : siblings.Max(f => f.SortOrder) + 1;
                var now = DateTime.UtcNow;
                var entity = new FolderEntity
                {
                    Id = Guid.NewGuid().ToString("N"),
                    ParentId = parentKey,
                    Name = trimmed,
                    Path = FolderPaths.ToDisplay(segments),
                    PathKey = key,
                    Depth = segments.Count - 1,
                    SortOrder = order,
                    CreatedAtUtc = now,
                    ImportedAtUtc = now,
                };
                _fsql.Insert(entity).ExecuteAffrows();
                result = ToFolderRecord(entity);
            });
            return result!;
        }, ct).ConfigureAwait(false);
    }

    public async Task RenameFolderAsync(string folderId, string newName, CancellationToken ct = default)
    {
        var trimmed = (newName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("A folder name is required.", nameof(newName));

        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<FolderEntity>().ToList();
                var target = entities.FirstOrDefault(f => f.Id == folderId)
                    ?? throw new InvalidOperationException("FOLDER_NOT_FOUND");
                if (string.Equals(target.Name, trimmed, StringComparison.Ordinal))
                    return;

                var original = SnapshotFolderValues(entities);
                target.Name = trimmed;
                RecalculateFolderPaths(entities);
                ApplyFolderTreeChanges(entities, original);
            });
        }, ct).ConfigureAwait(false);
    }

    public async Task MoveFolderAsync(string folderId, string? newParentId, CancellationToken ct = default)
    {
        var destinationId = newParentId ?? string.Empty;
        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<FolderEntity>().ToList();
                var target = entities.FirstOrDefault(f => f.Id == folderId)
                    ?? throw new InvalidOperationException("FOLDER_NOT_FOUND");
                if (destinationId.Length > 0 &&
                    entities.All(f => !string.Equals(f.Id, destinationId, StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("FOLDER_NOT_FOUND");
                }

                var descendants = GetDescendantIds(entities, folderId);
                if (destinationId.Length > 0 &&
                    (string.Equals(destinationId, folderId, StringComparison.Ordinal) ||
                     descendants.Contains(destinationId)))
                {
                    throw new InvalidOperationException("CANNOT_MOVE_INTO_SELF");
                }

                if (string.Equals(target.ParentId, destinationId, StringComparison.Ordinal))
                    return;

                var original = SnapshotFolderValues(entities);
                var siblings = entities
                    .Where(f => f.Id != folderId && string.Equals(f.ParentId, destinationId, StringComparison.Ordinal))
                    .ToList();
                target.ParentId = destinationId;
                target.SortOrder = siblings.Count == 0 ? 0 : siblings.Max(f => f.SortOrder) + 1;
                RecalculateFolderPaths(entities);
                ApplyFolderTreeChanges(entities, original);
            });
        }, ct).ConfigureAwait(false);
    }

    public async Task<FolderDeleteResult> DeleteFolderAsync(string folderId, CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            var foldersDeleted = 0;
            var linksDeleted = 0;
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<FolderEntity>().ToList();
                if (entities.All(f => !string.Equals(f.Id, folderId, StringComparison.Ordinal)))
                    throw new InvalidOperationException("FOLDER_NOT_FOUND");

                var folderIds = GetDescendantIds(entities, folderId);
                folderIds.Add(folderId);
                var linkIds = _fsql.Select<LinkEntity>()
                    .ToList(l => new { l.Id, l.FolderId })
                    .Where(l => l.FolderId is not null && folderIds.Contains(l.FolderId))
                    .Select(l => l.Id)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (linkIds.Count > 0)
                {
                    _fsql.Delete<LinkTagEntity>().Where(lt => linkIds.Contains(lt.LinkId)).ExecuteAffrows();
                    _fsql.Delete<LinkEntity>().Where(l => linkIds.Contains(l.Id)).ExecuteAffrows();
                    CleanupOrphanTags();
                }
                _fsql.Delete<FolderEntity>().Where(f => folderIds.Contains(f.Id)).ExecuteAffrows();
                foldersDeleted = folderIds.Count;
                linksDeleted = linkIds.Count;
            });
            return new FolderDeleteResult(foldersDeleted, linksDeleted);
        }, ct).ConfigureAwait(false);
    }

    private static FolderRecord ToFolderRecord(FolderEntity entity) => new()
    {
        Id = entity.Id,
        ParentId = entity.ParentId,
        Name = entity.Name,
        Path = entity.Path,
        Depth = entity.Depth,
        SortOrder = entity.SortOrder,
        ImportedAtUtc = FromDbDate(entity.ImportedAtUtc),
    };

    private static List<string> BuildFolderSegments(FolderEntity folder, IReadOnlyDictionary<string, FolderEntity> byId)
    {
        var segments = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        FolderEntity? current = folder;
        while (current is not null && visited.Add(current.Id))
        {
            segments.Insert(0, current.Name);
            current = !string.IsNullOrEmpty(current.ParentId) && byId.TryGetValue(current.ParentId, out var parent)
                ? parent
                : null;
        }
        return segments;
    }

    private static HashSet<string> GetDescendantIds(IReadOnlyList<FolderEntity> entities, string folderId)
    {
        var children = entities
            .GroupBy(f => f.ParentId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var result = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(folderId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!result.Add(current))
                continue;
            if (children.TryGetValue(current, out var list))
            {
                foreach (var child in list)
                    pending.Push(child.Id);
            }
        }
        result.Remove(folderId);
        return result;
    }

    private static Dictionary<string, (string Name, string ParentId, string Path, string PathKey, int Depth, int SortOrder)>
        SnapshotFolderValues(IEnumerable<FolderEntity> entities)
        => entities.ToDictionary(
            f => f.Id,
            f => (f.Name, f.ParentId, f.Path, f.PathKey, f.Depth, f.SortOrder),
            StringComparer.Ordinal);

    private static void RecalculateFolderPaths(List<FolderEntity> entities)
    {
        var byId = entities.ToDictionary(f => f.Id, StringComparer.Ordinal);
        var cache = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);

        List<string> Visit(FolderEntity folder)
        {
            if (cache.TryGetValue(folder.Id, out var cached))
                return cached;
            if (!visiting.Add(folder.Id))
                throw new InvalidOperationException("FOLDER_CYCLE");

            var name = folder.Name.Trim();
            if (name.Length == 0)
                throw new InvalidOperationException("FOLDER_NAME_REQUIRED");
            var segments = !string.IsNullOrEmpty(folder.ParentId) && byId.TryGetValue(folder.ParentId, out var parent)
                ? [.. Visit(parent), name]
                : new List<string> { name };
            var path = FolderPaths.ToDisplay(segments);
            var key = FolderPaths.ToKey(segments);
            if (!usedKeys.Add(key))
                throw new InvalidOperationException("DUPLICATE_FOLDER");

            folder.Name = name;
            folder.Path = path;
            folder.PathKey = key;
            folder.Depth = segments.Count - 1;
            cache[folder.Id] = segments;
            visiting.Remove(folder.Id);
            return segments;
        }

        foreach (var folder in entities)
            Visit(folder);
    }

    private void ApplyFolderTreeChanges(
        IEnumerable<FolderEntity> entities,
        IReadOnlyDictionary<string, (string Name, string ParentId, string Path, string PathKey, int Depth, int SortOrder)> original)
    {
        foreach (var folder in entities)
        {
            var before = original[folder.Id];
            var changed = !string.Equals(before.Name, folder.Name, StringComparison.Ordinal) ||
                          !string.Equals(before.ParentId, folder.ParentId, StringComparison.Ordinal) ||
                          !string.Equals(before.Path, folder.Path, StringComparison.Ordinal) ||
                          !string.Equals(before.PathKey, folder.PathKey, StringComparison.Ordinal) ||
                          before.Depth != folder.Depth ||
                          before.SortOrder != folder.SortOrder;
            if (!changed)
                continue;

            _fsql.Update<FolderEntity>().SetSource(folder).ExecuteAffrows();
            if (!string.Equals(before.Path, folder.Path, StringComparison.Ordinal))
            {
                _fsql.Update<LinkEntity>()
                    .Set(l => l.FolderPath, folder.Path)
                    .Where(l => l.FolderId == folder.Id)
                    .ExecuteAffrows();
            }
        }
    }

    // ---------------------------------------------------------------------
    // Writes
    // ---------------------------------------------------------------------

    public async Task<bool> AddLinkAsync(LinkRecord link, IEnumerable<string>? tags = null, CancellationToken ct = default)
    {
        if (!UrlNormalizer.TryNormalize(link.Url, out var normalized, out var uri) || uri is null)
            throw new ArgumentException("A valid HTTP(S) URL is required.", nameof(link));

        link.Url = uri.ToString();
        link.NormalizedUrl = normalized;
        link.Domain = UrlNormalizer.GetDomain(link.Url);
        var tagList = TagNormalizer.Normalize(tags ?? link.Tags);

        return await RunWriteAsync(() =>
        {
            if (ExistsByNormalizedUrl(normalized, excludingId: null))
                return false;

            _fsql.Ado.Transaction(() =>
            {
                var folderState = new FolderWriteState(_fsql);
                var segments = FolderPaths.FromLegacyPath(link.FolderPath);
                var folder = folderState.EnsureChain(segments, DateTime.UtcNow);
                link.FolderId = folder?.Id ?? string.Empty;
                link.FolderPath = folder?.Path ?? string.Empty;
                link.SortOrder = NextLinkSortOrder();

                _fsql.Insert(ToEntity(link)).ExecuteAffrows();
                if (tagList.Count > 0)
                    ReplaceTagsCore(link.Id, TagSources.Manual, tagList);
            });

            link.Tags = tagList;
            return true;
        }, ct).ConfigureAwait(false);
    }

    public Task<ImportResult> ImportAsync(IReadOnlyList<BookmarkEntry> bookmarks, CancellationToken ct = default)
        => ImportAsync(bookmarks, [], ct);

    public async Task<ImportResult> ImportAsync(
        IReadOnlyList<BookmarkEntry> bookmarks,
        IReadOnlyList<BookmarkFolder> folders,
        CancellationToken ct = default)
    {
        if (bookmarks.Count == 0 && folders.Count == 0)
            return new ImportResult(0, 0, 0);

        return await RunWriteAsync(() =>
        {
            var added = 0;
            var skipped = 0;
            var foldersAdded = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var now = DateTimeOffset.UtcNow;
            var nowDb = ToDbDate(now);

            _fsql.Ado.Transaction(() =>
            {
                var folderState = new FolderWriteState(_fsql);
                folderState.MergeTree(folders, nowDb, ref foldersAdded);
                var nextSortOrder = NextLinkSortOrder();

                foreach (var bookmark in bookmarks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!UrlNormalizer.TryNormalize(bookmark.Url, out var normalized, out _))
                    {
                        skipped++;
                        continue;
                    }

                    if (!seen.Add(normalized) || ExistsByNormalizedUrl(normalized, excludingId: null))
                    {
                        skipped++;
                        continue;
                    }

                    var link = LinkFactory.FromBookmark(bookmark);
                    var segments = bookmark.FolderSegments.Count > 0
                        ? FolderPaths.NormalizeSegments(bookmark.FolderSegments)
                        : FolderPaths.FromLegacyPath(bookmark.FolderPath);
                    var folder = folderState.EnsureChain(segments, nowDb);
                    link.FolderId = folder?.Id ?? string.Empty;
                    link.FolderPath = folder?.Path ?? string.Empty;
                    link.SortOrder = nextSortOrder++;
                    link.ImportedAtUtc = now;
                    _fsql.Insert(ToEntity(link)).ExecuteAffrows();

                    var tags = TagNormalizer.Normalize(bookmark.Tags);
                    if (tags.Count > 0)
                        ReplaceTagsCore(link.Id, TagSources.Imported, tags);
                    added++;
                }
            });

            return new ImportResult(bookmarks.Count, added, skipped, foldersAdded);
        }, ct).ConfigureAwait(false);
    }

    public async Task UpdateDetailsAsync(
        string id,
        string title,
        string url,
        string folderPath,
        string description,
        string summary,
        string category,
        IEnumerable<string> displayedTags,
        CancellationToken ct = default)
    {
        if (!UrlNormalizer.TryNormalize(url, out var normalized, out var uri) || uri is null)
            throw new ArgumentException("A valid HTTP(S) URL is required.", nameof(url));

        var isGitHubHost = GitHubUrl.IsGitHubHost(uri);
        var hasRepo = GitHubUrl.TryParseRepo(uri.ToString(), out var owner, out var repo);
        var domain = UrlNormalizer.GetDomain(uri.ToString());
        var tags = TagNormalizer.Normalize(displayedTags);

        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                if (ExistsByNormalizedUrl(normalized, excludingId: id))
                    throw new InvalidOperationException("DUPLICATE_URL");

                var entity = _fsql.Select<LinkEntity>().Where(l => l.Id == id).First();
                if (entity is null)
                    return;

                var folderState = new FolderWriteState(_fsql);
                var segments = FolderPaths.FromLegacyPath(folderPath);
                var folder = folderState.EnsureChain(segments, DateTime.UtcNow);

                entity.Url = uri.ToString();
                entity.NormalizedUrl = normalized;
                entity.Title = title.Trim();
                entity.FolderId = folder?.Id;
                entity.FolderPath = folder?.Path ?? string.Empty;
                entity.Description = description.Trim();
                entity.Summary = summary.Trim();
                entity.Category = category.Trim();
                entity.Domain = domain;
                entity.IsGitHub = isGitHubHost;
                entity.GitHubOwner = hasRepo ? owner : string.Empty;
                entity.GitHubRepo = hasRepo ? repo : string.Empty;
                _fsql.Update<LinkEntity>().SetSource(entity).ExecuteAffrows();

                _fsql.Delete<LinkTagEntity>().Where(lt => lt.LinkId == id).ExecuteAffrows();
                if (tags.Count > 0)
                    ReplaceTagsCore(id, TagSources.Manual, tags);
                CleanupOrphanTags();
            });
        }, ct).ConfigureAwait(false);
    }

    public async Task SetFavoriteAsync(string id, bool isFavorite, CancellationToken ct = default)
    {
        await RunWriteAsync(() =>
        {
            _fsql.Update<LinkEntity>()
                .Set(l => l.IsFavorite, isFavorite)
                .Where(l => l.Id == id)
                .ExecuteAffrows();
        }, ct).ConfigureAwait(false);
    }

    public async Task DeleteLinksAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var idList = ids.Distinct(StringComparer.Ordinal).ToList();
        if (idList.Count == 0)
            return;

        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                _fsql.Delete<LinkTagEntity>().Where(lt => idList.Contains(lt.LinkId)).ExecuteAffrows();
                _fsql.Delete<LinkEntity>().Where(l => idList.Contains(l.Id)).ExecuteAffrows();
                CleanupOrphanTags();
            });
        }, ct).ConfigureAwait(false);
    }

    public async Task SetAnalysisStateAsync(string id, AnalysisStatus status, string error = "", CancellationToken ct = default)
    {
        await RunWriteAsync(() =>
        {
            _fsql.Update<LinkEntity>()
                .Set(l => l.AnalysisStatus, (int)status)
                .Set(l => l.AnalysisError, error)
                .Where(l => l.Id == id)
                .ExecuteAffrows();
        }, ct).ConfigureAwait(false);
    }

    public async Task UpdateAnalysisSuccessAsync(
        string linkId,
        string summary,
        string category,
        IEnumerable<string> llmTags,
        string providerName,
        string model,
        CancellationToken ct = default)
    {
        var tags = TagNormalizer.Normalize(llmTags);

        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                DateTime? analyzedAt = DateTime.UtcNow;
                _fsql.Update<LinkEntity>()
                    .Set(l => l.Summary, summary.Trim())
                    .Set(l => l.Category, category.Trim())
                    .Set(l => l.AnalysisStatus, (int)AnalysisStatus.Done)
                    .Set(l => l.AnalysisError, string.Empty)
                    .Set(l => l.AnalyzedAtUtc, analyzedAt)
                    .Set(l => l.AnalysisProviderName, providerName)
                    .Set(l => l.AnalysisModel, model)
                    .Where(l => l.Id == linkId)
                    .ExecuteAffrows();

                ReplaceTagsCore(linkId, TagSources.Llm, tags);
                CleanupOrphanTags();
            });
        }, ct).ConfigureAwait(false);
    }

    public async Task UpdateGitHubAsync(
        string linkId,
        GitHubRepoInfo info,
        IEnumerable<string>? extraTags = null,
        CancellationToken ct = default)
    {
        var topicsJson = JsonSerializer.Serialize(info.Topics);
        var ghTags = new List<string> { "github" };
        if (!string.IsNullOrWhiteSpace(info.Language))
            ghTags.Add(info.Language);
        ghTags.AddRange(info.Topics.Take(4));
        if (extraTags is not null)
            ghTags.AddRange(extraTags);
        var normalizedTags = TagNormalizer.Normalize(ghTags);

        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                var entity = _fsql.Select<LinkEntity>().Where(l => l.Id == linkId).First();
                if (entity is null)
                    return;

                entity.IsGitHub = true;
                entity.GitHubOwner = info.Owner;
                entity.GitHubRepo = info.Name;
                entity.GitHubDescription = info.Description;
                entity.GitHubStars = info.Stars;
                entity.GitHubForks = info.Forks;
                entity.GitHubLanguage = info.Language;
                entity.GitHubTopicsJson = topicsJson;
                entity.GitHubLicense = info.License;
                entity.GitHubHomepage = info.Homepage;
                entity.GitHubDefaultBranch = info.DefaultBranch;
                entity.GitHubHtmlUrl = info.HtmlUrl;
                entity.GitHubArchived = info.Archived;
                entity.GitHubSyncedAtUtc = DateTime.UtcNow;
                _fsql.Update<LinkEntity>().SetSource(entity).ExecuteAffrows();

                ReplaceTagsCore(linkId, TagSources.GitHub, normalizedTags);
                CleanupOrphanTags();
            });
        }, ct).ConfigureAwait(false);
    }

    public async Task UpdateDescriptionIfEmptyAsync(string linkId, string description, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(description))
            return;

        await RunWriteAsync(() =>
        {
            _fsql.Update<LinkEntity>()
                .Set(l => l.Description, description.Trim())
                .Where(l => l.Id == linkId && l.Description == string.Empty)
                .ExecuteAffrows();
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Synchronous helpers used inside FreeSql transactions (under _writeGate)
    // ---------------------------------------------------------------------

    private bool ExistsByNormalizedUrl(string normalizedUrl, string? excludingId)
    {
        var query = _fsql.Select<LinkEntity>().Where(l => l.NormalizedUrl == normalizedUrl);
        if (excludingId is not null)
            query = query.Where(l => l.Id != excludingId);
        return query.Count() > 0;
    }

    private void ReplaceTagsCore(string linkId, string source, IReadOnlyList<string> tags)
    {
        _fsql.Delete<LinkTagEntity>()
            .Where(lt => lt.LinkId == linkId && lt.Source == source)
            .ExecuteAffrows();

        foreach (var tag in tags)
        {
            var tagId = EnsureTagId(tag);
            _fsql.Insert(new LinkTagEntity { LinkId = linkId, TagId = tagId, Source = source }).ExecuteAffrows();
        }
    }

    private long EnsureTagId(string name)
    {
        var normalizedName = name.Trim().ToLowerInvariant();
        var existing = _fsql.Select<TagEntity>()
            .Where(t => t.NormalizedName == normalizedName)
            .First();
        if (existing is not null)
            return existing.Id;

        return _fsql.Insert(new TagEntity { Name = name.Trim(), NormalizedName = normalizedName })
            .ExecuteIdentity();
    }

    private void CleanupOrphanTags()
    {
        var usedTagIds = _fsql.Select<LinkTagEntity>()
            .ToList(lt => lt.TagId)
            .Distinct()
            .ToList();

        if (usedTagIds.Count == 0)
            _fsql.Delete<TagEntity>().Where(t => t.Id > 0).ExecuteAffrows();
        else
            _fsql.Delete<TagEntity>().Where(t => !usedTagIds.Contains(t.Id)).ExecuteAffrows();
    }

    private int NextLinkSortOrder()
    {
        var max = _fsql.Select<LinkEntity>().Max(l => l.SortOrder);
        return max is null ? 0 : max.Value + 1;
    }

    private void BackfillLegacyFolders()
    {
        var legacyLinks = _fsql.Select<LinkEntity>()
            .Where(l => (l.FolderId == null || l.FolderId == string.Empty) && l.FolderPath != string.Empty)
            .ToList();
        if (legacyLinks.Count == 0)
            return;

        var folderState = new FolderWriteState(_fsql);
        foreach (var link in legacyLinks)
        {
            var segments = FolderPaths.FromLegacyPath(link.FolderPath);
            if (segments.Count == 0)
                continue;
            var folder = folderState.EnsureChain(segments, link.ImportedAtUtc);
            if (folder is null)
                continue;
            link.FolderId = folder.Id;
            link.FolderPath = folder.Path;
            _fsql.Update<LinkEntity>()
                .Set(l => l.FolderId, folder.Id)
                .Set(l => l.FolderPath, folder.Path)
                .Where(l => l.Id == link.Id)
                .ExecuteAffrows();
        }
    }

    /// <summary>
    /// Loads the folder table once per transaction and creates/merges folders while keeping
    /// sibling order and case-insensitive path uniqueness.
    /// </summary>
    private sealed class FolderWriteState
    {
        private readonly IFreeSql _fsql;
        private readonly Dictionary<string, FolderEntity> _byKey;
        private readonly Dictionary<string, int> _nextOrder;

        public FolderWriteState(IFreeSql fsql)
        {
            _fsql = fsql;
            var existing = fsql.Select<FolderEntity>().ToList();
            _byKey = existing.ToDictionary(f => f.PathKey, StringComparer.Ordinal);
            _nextOrder = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var group in existing.GroupBy(f => f.ParentId, StringComparer.Ordinal))
                _nextOrder[group.Key] = group.Max(f => f.SortOrder) + 1;
        }

        public void MergeTree(IReadOnlyList<BookmarkFolder> nodes, DateTime nowUtc, ref int foldersAdded)
            => MergeTree(nodes, string.Empty, [], nowUtc, ref foldersAdded);

        private void MergeTree(
            IReadOnlyList<BookmarkFolder> nodes,
            string parentId,
            List<string> parentSegments,
            DateTime nowUtc,
            ref int foldersAdded)
        {
            foreach (var node in nodes)
            {
                var name = node.Name.Trim();
                if (name.Length == 0)
                {
                    MergeTree(node.Children, parentId, parentSegments, nowUtc, ref foldersAdded);
                    continue;
                }

                var segments = new List<string>(parentSegments) { name };
                var key = FolderPaths.ToKey(segments);
                if (!_byKey.TryGetValue(key, out var entity))
                {
                    // New folders in a parsed tree are appended in source order; existing folders keep
                    // their position and are reused (matched by the case-insensitive path key).
                    var order = _nextOrder.TryGetValue(parentId, out var next) ? next : 0;
                    entity = new FolderEntity
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        ParentId = parentId,
                        Name = name,
                        Path = FolderPaths.ToDisplay(segments),
                        PathKey = key,
                        Depth = segments.Count - 1,
                        SortOrder = order,
                        CreatedAtUtc = nowUtc,
                        ImportedAtUtc = nowUtc,
                    };
                    _fsql.Insert(entity).ExecuteAffrows();
                    _byKey[key] = entity;
                    _nextOrder[parentId] = order + 1;
                    foldersAdded++;
                }

                if (!_nextOrder.ContainsKey(entity.Id))
                    _nextOrder[entity.Id] = 0;

                MergeTree(node.Children, entity.Id, segments, nowUtc, ref foldersAdded);
            }
        }

        public FolderEntity? EnsureChain(IReadOnlyList<string> segments, DateTime nowUtc)
        {
            if (segments.Count == 0)
                return null;

            var parentId = string.Empty;
            var prefix = new List<string>();
            FolderEntity? current = null;
            foreach (var segment in segments)
            {
                var name = segment.Trim();
                if (name.Length == 0)
                    continue;

                prefix.Add(name);
                var key = FolderPaths.ToKey(prefix);
                if (!_byKey.TryGetValue(key, out var entity))
                {
                    var order = _nextOrder.TryGetValue(parentId, out var next) ? next : 0;
                    entity = new FolderEntity
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        ParentId = parentId,
                        Name = name,
                        Path = FolderPaths.ToDisplay(prefix),
                        PathKey = key,
                        Depth = prefix.Count - 1,
                        SortOrder = order,
                        CreatedAtUtc = nowUtc,
                        ImportedAtUtc = nowUtc,
                    };
                    _fsql.Insert(entity).ExecuteAffrows();
                    _byKey[key] = entity;
                    _nextOrder[parentId] = order + 1;
                    _nextOrder[entity.Id] = 0;
                }

                parentId = entity.Id;
                current = entity;
            }

            return current;
        }
    }

    // ---------------------------------------------------------------------
    // Gate, mapping and conversion helpers
    // ---------------------------------------------------------------------

    private async Task RunWriteAsync(Action action, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(action, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<T> RunWriteAsync<T>(Func<T> action, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(action, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static LinkEntity ToEntity(LinkRecord link) => new()
    {
        Id = link.Id,
        Url = link.Url,
        NormalizedUrl = string.IsNullOrWhiteSpace(link.NormalizedUrl)
            ? UrlNormalizer.TryNormalize(link.Url, out var normalized, out _) ? normalized : link.Url
            : link.NormalizedUrl,
        Title = link.Title,
        Description = link.Description,
        Summary = link.Summary,
        Category = link.Category,
        FolderId = string.IsNullOrEmpty(link.FolderId) ? null : link.FolderId,
        FolderPath = link.FolderPath,
        SortOrder = link.SortOrder,
        SourceBrowser = link.SourceBrowser,
        SourceFile = link.SourceFile,
        Domain = string.IsNullOrWhiteSpace(link.Domain) ? UrlNormalizer.GetDomain(link.Url) : link.Domain,
        IsFavorite = link.IsFavorite,
        CreatedAtUtc = ToDbDate(link.CreatedAtUtc),
        ImportedAtUtc = ToDbDate(link.ImportedAtUtc),
        AnalysisStatus = (int)link.AnalysisStatus,
        AnalysisError = link.AnalysisError,
        AnalyzedAtUtc = link.AnalyzedAtUtc is null ? null : ToDbDate(link.AnalyzedAtUtc.Value),
        AnalysisProviderName = link.AnalysisProviderName,
        AnalysisModel = link.AnalysisModel,
        IsGitHub = link.IsGitHub,
        GitHubOwner = link.GitHubOwner,
        GitHubRepo = link.GitHubRepo,
        GitHubDescription = link.GitHubDescription,
        GitHubStars = link.GitHubStars,
        GitHubForks = link.GitHubForks,
        GitHubLanguage = link.GitHubLanguage,
        GitHubTopicsJson = JsonSerializer.Serialize(link.GitHubTopics),
        GitHubLicense = link.GitHubLicense,
        GitHubHomepage = link.GitHubHomepage,
        GitHubDefaultBranch = link.GitHubDefaultBranch,
        GitHubHtmlUrl = link.GitHubHtmlUrl,
        GitHubArchived = link.GitHubArchived,
        GitHubSyncedAtUtc = link.GitHubSyncedAtUtc is null ? null : ToDbDate(link.GitHubSyncedAtUtc.Value),
    };

    private static LinkRecord ToRecord(LinkEntity entity, List<string> tags) => new()
    {
        Id = entity.Id,
        Url = entity.Url,
        NormalizedUrl = entity.NormalizedUrl,
        Title = entity.Title,
        Description = entity.Description,
        Summary = entity.Summary,
        Category = entity.Category,
        FolderId = entity.FolderId ?? string.Empty,
        FolderPath = entity.FolderPath,
        SortOrder = entity.SortOrder ?? 0,
        SourceBrowser = entity.SourceBrowser,
        SourceFile = entity.SourceFile,
        Domain = entity.Domain,
        IsFavorite = entity.IsFavorite,
        CreatedAtUtc = FromDbDate(entity.CreatedAtUtc),
        ImportedAtUtc = FromDbDate(entity.ImportedAtUtc),
        AnalysisStatus = (AnalysisStatus)entity.AnalysisStatus,
        AnalysisError = entity.AnalysisError,
        AnalyzedAtUtc = entity.AnalyzedAtUtc is null ? null : FromDbDate(entity.AnalyzedAtUtc.Value),
        AnalysisProviderName = entity.AnalysisProviderName,
        AnalysisModel = entity.AnalysisModel,
        IsGitHub = entity.IsGitHub,
        GitHubOwner = entity.GitHubOwner,
        GitHubRepo = entity.GitHubRepo,
        GitHubDescription = entity.GitHubDescription,
        GitHubStars = entity.GitHubStars,
        GitHubForks = entity.GitHubForks,
        GitHubLanguage = entity.GitHubLanguage,
        GitHubTopics = DeserializeTopics(entity.GitHubTopicsJson),
        GitHubLicense = entity.GitHubLicense,
        GitHubHomepage = entity.GitHubHomepage,
        GitHubDefaultBranch = entity.GitHubDefaultBranch,
        GitHubHtmlUrl = entity.GitHubHtmlUrl,
        GitHubArchived = entity.GitHubArchived,
        GitHubSyncedAtUtc = entity.GitHubSyncedAtUtc is null ? null : FromDbDate(entity.GitHubSyncedAtUtc.Value),
        Tags = [.. tags],
    };

    private static List<string> DeserializeTopics(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static DateTime ToDbDate(DateTimeOffset value) => value.ToUniversalTime().UtcDateTime;

    private static DateTimeOffset FromDbDate(DateTime value)
        => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
