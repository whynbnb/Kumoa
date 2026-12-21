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
public sealed partial class LinkRepository
{
    private readonly string _databasePath;
    private readonly IFreeSql _fsql;

    // SQLite allows a single writer at a time. Serialising write operations keeps transactions
    // short and avoids "database is locked" errors when several analyses finish together.
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    // FreeSql AOP interceptor turning DELETE statements into soft-delete UPDATEs.
    private readonly SoftDeleteAop _softDelete = new();

    private const string SoftDeleteFilter = "soft_delete";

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

        _softDelete.Attach(_fsql);

        // Soft-deleted rows are invisible to every normal query/update/delete.
        _fsql.GlobalFilter.Apply<LinkEntity>(SoftDeleteFilter, l => !l.IsDeleted);
        _fsql.GlobalFilter.Apply<FolderEntity>(SoftDeleteFilter, f => !f.IsDeleted);
        _fsql.GlobalFilter.Apply<VirtualFolderEntity>(SoftDeleteFilter, f => !f.IsDeleted);
        _fsql.GlobalFilter.Apply<SyncSourceEntity>(SoftDeleteFilter, s => !s.IsDeleted);
        _fsql.GlobalFilter.Apply<SyncItemEntity>(SoftDeleteFilter, i => !i.IsDeleted);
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
                typeof(FolderEntity),
                typeof(VirtualFolderEntity),
                typeof(VirtualFolderLinkEntity),
                typeof(AnalysisHistoryEntity),
                typeof(PageSnapshotEntity),
                typeof(ImportSourceEntity),
                typeof(ImportRunEntity),
                typeof(SyncSourceEntity),
                typeof(SyncItemEntity));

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

        var tagsByLink = await LoadTagsByLinkAsync(ct).ConfigureAwait(false);
        var virtualSnapshot = await LoadVirtualFolderSnapshotAsync(ct).ConfigureAwait(false);

        return entities
            .Select(entity => ToRecord(
                entity,
                tagsByLink.TryGetValue(entity.Id, out var linkTagNames) ? linkTagNames : [],
                virtualSnapshot))
            .ToList();
    }

    // ---------------------------------------------------------------------
    // Manual URL cleanup
    // ---------------------------------------------------------------------

    public Task<LinkCleanupPreview> PreviewLinkCleanupAsync(LinkCleanupRules rules, CancellationToken ct = default)
        => PreviewLinkCleanupCoreAsync(rules, linkId: null, LinkCleanupScopes.All, ct);

    public Task<LinkCleanupPreview> PreviewLinkCleanupAsync(
        LinkCleanupRules rules,
        LinkCleanupScope scope,
        CancellationToken ct = default)
        => PreviewLinkCleanupCoreAsync(rules, linkId: null, scope ?? LinkCleanupScopes.All, ct);

    public Task<LinkCleanupPreview> PreviewLinkCleanupForLinkAsync(string linkId, LinkCleanupRules rules, CancellationToken ct = default)
        => PreviewLinkCleanupCoreAsync(rules, linkId, LinkCleanupScopes.All, ct);

    private async Task<LinkCleanupPreview> PreviewLinkCleanupCoreAsync(
        LinkCleanupRules rules,
        string? linkId,
        LinkCleanupScope scope,
        CancellationToken ct)
    {
        var entities = await _fsql.Select<LinkEntity>()
            .OrderBy(l => l.ImportedAtUtc)
            .OrderBy(l => l.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var folders = scope.Kind == LinkCleanupScopeKind.Folder
            ? await _fsql.Select<FolderEntity>().ToListAsync(ct).ConfigureAwait(false)
            : null;
        var target = BuildLinkCleanupTargetPredicate(scope, folders);
        if (!string.IsNullOrEmpty(linkId))
        {
            var singleId = linkId;
            target = e => string.Equals(e.Id, singleId, StringComparison.Ordinal);
        }
        var (changes, issues) = ComputeLinkCleanup(entities, rules, target);
        return new LinkCleanupPreview(changes, issues);
    }

    public Task<LinkCleanupApplyResult> ApplyLinkCleanupAsync(LinkCleanupRules rules, CancellationToken ct = default)
        => ApplyLinkCleanupCoreAsync(rules, linkId: null, LinkCleanupScopes.All, ct);

    public Task<LinkCleanupApplyResult> ApplyLinkCleanupAsync(
        LinkCleanupRules rules,
        LinkCleanupScope scope,
        CancellationToken ct = default)
        => ApplyLinkCleanupCoreAsync(rules, linkId: null, scope ?? LinkCleanupScopes.All, ct);

    public Task<LinkCleanupApplyResult> ApplyLinkCleanupForLinkAsync(string linkId, LinkCleanupRules rules, CancellationToken ct = default)
        => ApplyLinkCleanupCoreAsync(rules, linkId, LinkCleanupScopes.All, ct);

    private async Task<LinkCleanupApplyResult> ApplyLinkCleanupCoreAsync(
        LinkCleanupRules rules,
        string? linkId,
        LinkCleanupScope scope,
        CancellationToken ct)
    {
        if (rules == LinkCleanupRules.None)
            return new LinkCleanupApplyResult(0, 0);

        return await RunWriteAsync(() =>
        {
            var result = new LinkCleanupApplyResult(0, 0);
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<LinkEntity>()
                    .OrderBy(l => l.ImportedAtUtc)
                    .OrderBy(l => l.Id)
                    .ToList();
                var folders = scope.Kind == LinkCleanupScopeKind.Folder
                    ? _fsql.Select<FolderEntity>().ToList()
                    : null;
                var target = BuildLinkCleanupTargetPredicate(scope, folders);
                if (!string.IsNullOrEmpty(linkId))
                {
                    var singleId = linkId;
                    target = e => string.Equals(e.Id, singleId, StringComparison.Ordinal);
                }
                var (changes, _) = ComputeLinkCleanup(entities, rules, target);
                var byId = entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
                var updated = 0;
                var skipped = 0;
                foreach (var change in changes)
                {
                    if (change.Conflict)
                    {
                        skipped++;
                        continue;
                    }

                    if (!UrlNormalizer.TryNormalize(change.NewUrl, out var normalized, out var uri) || uri is null)
                    {
                        skipped++;
                        continue;
                    }

                    var entity = byId[change.LinkId];
                    entity.Url = change.NewUrl;
                    entity.NormalizedUrl = normalized;
                    entity.ActiveUrlKey = normalized;
                    entity.Domain = UrlNormalizer.GetDomain(change.NewUrl);
                    if (!string.IsNullOrWhiteSpace(change.NewTitle))
                        entity.Title = change.NewTitle;
                    if (GitHubUrl.TryParseRepo(change.NewUrl, out var owner, out var repo))
                    {
                        entity.IsGitHub = true;
                        entity.GitHubOwner = owner;
                        entity.GitHubRepo = repo;
                    }

                    _fsql.Update<LinkEntity>().SetSource(entity).ExecuteAffrows();
                    updated++;
                }

                result = new LinkCleanupApplyResult(updated, skipped);
            });
            return result;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves one conflicting cleanup item directly. When the cleaned URL already belongs to
    /// another active link, the source link's tag assignments are merged into the existing target
    /// and the source link is moved to the trash (soft deleted). Otherwise the source link is
    /// updated in place.
    /// </summary>
    public async Task<LinkCleanupConflictResolutionResult> ResolveLinkCleanupConflictAsync(
        string linkId,
        string targetUrl,
        string? targetTitle = null,
        CancellationToken ct = default)
    {
        if (!UrlNormalizer.TryNormalize(targetUrl, out var normalizedTarget, out var uri) || uri is null)
            throw new ArgumentException("A valid HTTP(S) URL is required.", nameof(targetUrl));

        var storedUrl = targetUrl.Trim();
        var domain = UrlNormalizer.GetDomain(storedUrl);
        var hasRepo = GitHubUrl.TryParseRepo(storedUrl, out var owner, out var repo);

        return await RunWriteAsync(() =>
        {
            var result = new LinkCleanupConflictResolutionResult(
                LinkCleanupConflictResolutionKind.NotFound, linkId, string.Empty, string.Empty);
            _fsql.Ado.Transaction(() =>
            {
                var entity = _fsql.Select<LinkEntity>().Where(l => l.Id == linkId).First();
                if (entity is null)
                    return;

                var existing = _fsql.Select<LinkEntity>()
                    .Where(l => l.Id != linkId && l.NormalizedUrl == normalizedTarget)
                    .First();
                if (existing is not null)
                {
                    var sourceTags = _fsql.Select<LinkTagEntity>()
                        .Where(lt => lt.LinkId == linkId)
                        .ToList();
                    var targetTags = _fsql.Select<LinkTagEntity>()
                        .Where(lt => lt.LinkId == existing.Id)
                        .ToList();
                    var seen = targetTags
                        .Select(lt => (lt.TagId, lt.Source))
                        .ToHashSet();
                    foreach (var tag in sourceTags)
                    {
                        if (!seen.Add((tag.TagId, tag.Source)))
                            continue;
                        _fsql.Insert(new LinkTagEntity
                        {
                            LinkId = existing.Id,
                            TagId = tag.TagId,
                            Source = tag.Source,
                        }).ExecuteAffrows();
                    }

                    // Transfer reference-counted virtual folder memberships to the target link so
                    // cleanup collisions keep shared collections alive.
                    var sourceMemberships = _fsql.Select<VirtualFolderLinkEntity>()
                        .Where(m => m.LinkId == linkId)
                        .ToList();
                    var targetFolderIds = _fsql.Select<VirtualFolderLinkEntity>()
                        .Where(m => m.LinkId == existing.Id)
                        .ToList()
                        .Select(m => m.VirtualFolderId)
                        .ToHashSet(StringComparer.Ordinal);
                    var addedShares = 0;
                    foreach (var membership in sourceMemberships)
                    {
                        if (targetFolderIds.Contains(membership.VirtualFolderId))
                            continue;
                        _fsql.Update<VirtualFolderLinkEntity>()
                            .Set(m => m.LinkId, existing.Id)
                            .Where(m => m.VirtualFolderId == membership.VirtualFolderId && m.LinkId == linkId)
                            .ExecuteAffrows();
                        targetFolderIds.Add(membership.VirtualFolderId);
                        addedShares++;
                    }
                    if (addedShares > 0)
                    {
                        existing.HasBaseReference ??= true;
                        existing.ReferenceCount = Math.Max(0, existing.ReferenceCount ?? ((existing.HasBaseReference ?? true) ? 1 : 0)) + addedShares;
                        _fsql.Update<LinkEntity>()
                            .Set(l => l.ReferenceCount, existing.ReferenceCount)
                            .Set(l => l.HasBaseReference, existing.HasBaseReference)
                            .Where(l => l.Id == existing.Id)
                            .ExecuteAffrows();
                    }
                    _fsql.Delete<VirtualFolderLinkEntity>().Where(m => m.LinkId == linkId).ExecuteAffrows();

                    // Soft delete via AOP: the source link stays in the trash with its tag rows.
                    _fsql.Delete<LinkEntity>().Where(l => l.Id == linkId).ExecuteAffrows();
                    result = new LinkCleanupConflictResolutionResult(
                        LinkCleanupConflictResolutionKind.MergedIntoExisting,
                        linkId,
                        existing.Id,
                        existing.Url);
                    return;
                }

                entity.Url = storedUrl;
                entity.NormalizedUrl = normalizedTarget;
                entity.ActiveUrlKey = normalizedTarget;
                entity.Domain = domain;
                if (!string.IsNullOrWhiteSpace(targetTitle))
                    entity.Title = targetTitle;
                if (hasRepo)
                {
                    entity.IsGitHub = true;
                    entity.GitHubOwner = owner;
                    entity.GitHubRepo = repo;
                }
                _fsql.Update<LinkEntity>().SetSource(entity).ExecuteAffrows();
                result = new LinkCleanupConflictResolutionResult(
                    LinkCleanupConflictResolutionKind.UpdatedInPlace,
                    linkId,
                    string.Empty,
                    storedUrl);
            });
            return result;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Directly updates a link URL and optional title (used to undo a single-link cleanup).</summary>
    public async Task<bool> SetLinkUrlAsync(string linkId, string url, string? title = null, CancellationToken ct = default)
    {
        if (!UrlNormalizer.TryNormalize(url, out var normalized, out var uri) || uri is null)
            throw new ArgumentException("A valid HTTP(S) URL is required.", nameof(url));

        var storedUrl = uri.ToString();
        var domain = UrlNormalizer.GetDomain(storedUrl);
        var isGitHubHost = GitHubUrl.IsGitHubHost(uri);
        var hasRepo = GitHubUrl.TryParseRepo(storedUrl, out var owner, out var repo);

        return await RunWriteAsync(() =>
        {
            var updated = false;
            _fsql.Ado.Transaction(() =>
            {
                if (ExistsByNormalizedUrl(normalized, excludingId: linkId))
                    return;

                var entity = _fsql.Select<LinkEntity>().Where(l => l.Id == linkId).First();
                if (entity is null)
                    return;

                entity.Url = storedUrl;
                entity.NormalizedUrl = normalized;
                entity.ActiveUrlKey = normalized;
                entity.Domain = domain;
                if (!string.IsNullOrWhiteSpace(title))
                    entity.Title = title.Trim();
                entity.IsGitHub = isGitHubHost;
                entity.GitHubOwner = hasRepo ? owner : string.Empty;
                entity.GitHubRepo = hasRepo ? repo : string.Empty;
                _fsql.Update<LinkEntity>().SetSource(entity).ExecuteAffrows();
                updated = true;
            });
            return updated;
        }, ct).ConfigureAwait(false);
    }

    private static Func<LinkEntity, bool> BuildLinkCleanupTargetPredicate(
        LinkCleanupScope scope,
        IReadOnlyList<FolderEntity>? folders)
    {
        scope ??= LinkCleanupScopes.All;
        return scope.Kind switch
        {
            LinkCleanupScopeKind.Pending => e => !e.IsArchived &&
                (e.AnalysisStatus == (int)AnalysisStatus.New || e.AnalysisStatus == (int)AnalysisStatus.Failed),
            LinkCleanupScopeKind.Favorites => e => !e.IsArchived && e.IsFavorite,
            LinkCleanupScopeKind.GitHub => e => !e.IsArchived && e.IsGitHub,
            LinkCleanupScopeKind.Broken => e => !e.IsArchived && e.LinkHealthStatus == (int)LinkHealthStatus.Broken,
            LinkCleanupScopeKind.Archived => e => e.IsArchived,
            LinkCleanupScopeKind.Unfiled => e => !e.IsArchived && string.IsNullOrEmpty(e.FolderId),
            LinkCleanupScopeKind.Folder => BuildFolderCleanupPredicate(scope.Value, folders),
            _ => e => !e.IsArchived,
        };
    }

    private static Func<LinkEntity, bool> BuildFolderCleanupPredicate(
        string folderId,
        IReadOnlyList<FolderEntity>? folders)
    {
        if (string.IsNullOrEmpty(folderId))
            return e => !e.IsArchived && string.IsNullOrEmpty(e.FolderId);

        var children = (folders ?? [])
            .GroupBy(f => string.IsNullOrEmpty(f.ParentId) ? string.Empty : f.ParentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(folderId);
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            if (!ids.Add(id))
                continue;
            if (children.TryGetValue(id, out var nested))
            {
                foreach (var child in nested)
                    pending.Push(child.Id);
            }
        }
        return e => !e.IsArchived && !string.IsNullOrEmpty(e.FolderId) && ids.Contains(e.FolderId);
    }

    private static (List<LinkCleanupChange> Changes, List<LinkCleanupIssue> Issues) ComputeLinkCleanup(
        IReadOnlyList<LinkEntity> entities,
        LinkCleanupRules rules,
        Func<LinkEntity, bool>? targetFilter = null)
    {
        var changes = new List<LinkCleanupChange>();
        var issues = new List<LinkCleanupIssue>();
        if (rules == LinkCleanupRules.None)
            return (changes, issues);

        var occupied = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            var normalized = string.IsNullOrWhiteSpace(entity.NormalizedUrl)
                ? (UrlNormalizer.TryNormalize(entity.Url, out var parsed, out _) ? parsed : entity.Url)
                : entity.NormalizedUrl;
            occupied[normalized] = entity.Id;
        }

        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            if (targetFilter is not null && !targetFilter(entity))
                continue;
            if (!LinkCleaner.TryCleanUrl(entity.Url, rules, out var newUrl))
            {
                issues.Add(new LinkCleanupIssue(entity.Id, entity.Title, entity.Url, string.Empty, LinkCleanupIssueKind.InvalidUrl));
                continue;
            }

            var newTitle = entity.Title;
            if (rules.HasFlag(LinkCleanupRules.NormalizeGitHubTitle) &&
                entity.TitleCustomized != true &&
                LinkCleaner.TryGetCanonicalGitHubTitle(newUrl, out var canonicalTitle) &&
                !string.Equals(entity.Title, canonicalTitle, StringComparison.Ordinal))
            {
                newTitle = canonicalTitle;
            }

            var urlChanged = !string.Equals(newUrl, entity.Url, StringComparison.Ordinal);
            var titleChanged = !string.Equals(newTitle, entity.Title, StringComparison.Ordinal);
            if (!urlChanged && !titleChanged)
                continue;

            var conflict = false;
            if (urlChanged)
            {
                var normalized = UrlNormalizer.TryNormalize(newUrl, out var parsedNew, out _) ? parsedNew : newUrl;
                conflict = (occupied.TryGetValue(normalized, out var existingId) &&
                            !string.Equals(existingId, entity.Id, StringComparison.Ordinal)) ||
                           claimed.Contains(normalized);
                if (!conflict)
                    claimed.Add(normalized);
            }

            if (conflict)
                issues.Add(new LinkCleanupIssue(entity.Id, entity.Title, entity.Url, newUrl, LinkCleanupIssueKind.Conflict, newTitle));
            changes.Add(new LinkCleanupChange(entity.Id, entity.Title, entity.Url, newUrl, conflict, newTitle));
        }

        return (changes, issues);
    }

    /// <summary>Lists soft-deleted links in the trash (newest deletion first), including their preserved tags.</summary>
    public async Task<IReadOnlyList<LinkRecord>> GetDeletedLinksAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<LinkEntity>()
            .DisableGlobalFilter(SoftDeleteFilter)
            .Where(l => l.IsDeleted)
            .OrderByDescending(l => l.DeletedAtUtc)
            .OrderByDescending(l => l.ImportedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var tagsByLink = await LoadTagsByLinkAsync(ct).ConfigureAwait(false);
        var virtualSnapshot = await LoadVirtualFolderSnapshotAsync(ct).ConfigureAwait(false);

        return entities
            .Select(entity => ToRecord(
                entity,
                tagsByLink.TryGetValue(entity.Id, out var linkTagNames) ? linkTagNames : [],
                virtualSnapshot))
            .ToList();
    }

    private async Task<Dictionary<string, List<string>>> LoadTagsByLinkAsync(CancellationToken ct)
    {
        var linkTags = await _fsql.Select<LinkTagEntity>().ToListAsync(ct).ConfigureAwait(false);
        var tags = await _fsql.Select<TagEntity>().ToListAsync(ct).ConfigureAwait(false);
        var tagNames = tags.ToDictionary(t => t.Id, t => t.Name);

        return linkTags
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

        var virtualSnapshot = await LoadVirtualFolderSnapshotAsync(ct).ConfigureAwait(false);
        return ToRecord(entity, tags, virtualSnapshot);
    }

    public async Task<IReadOnlyList<FolderRecord>> GetFoldersAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<FolderEntity>()
            .OrderBy(f => f.ParentId)
            .OrderBy(f => f.SortOrder)
            .OrderBy(f => f.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(ToFolderRecord).ToList();
    }

    /// <summary>Lists soft-deleted folders in the trash (newest deletion first).</summary>
    public async Task<IReadOnlyList<FolderRecord>> GetDeletedFoldersAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<FolderEntity>()
            .DisableGlobalFilter(SoftDeleteFilter)
            .Where(f => f.IsDeleted && (f.DeletedBatchId == null || f.DeletedBatchId != VirtualConversionBatchId))
            .OrderByDescending(f => f.DeletedAtUtc)
            .OrderBy(f => f.Path)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(ToFolderRecord).ToList();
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
        var virtualFolderEntities = await _fsql.Select<VirtualFolderEntity>().ToListAsync(ct).ConfigureAwait(false);
        var virtualFolderLinkEntities = await _fsql.Select<VirtualFolderLinkEntity>().ToListAsync(ct).ConfigureAwait(false);
        var virtualSnapshot = BuildVirtualFolderSnapshot(virtualFolderEntities, virtualFolderLinkEntities);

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

        foreach (var entity in virtualFolderEntities
                     .OrderBy(f => f.ParentId)
                     .ThenBy(f => f.SortOrder)
                     .ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            backup.VirtualFolders.Add(new BackupVirtualFolder
            {
                Id = entity.Id,
                ParentId = entity.ParentId,
                Name = entity.Name,
                SortOrder = entity.SortOrder,
                Depth = entity.Depth,
                ImportedAtUtc = FromDbDate(entity.ImportedAtUtc),
                IncludeInTotalsAndAnalysis = entity.IncludeInTotalsAndAnalysis ?? false,
            });
        }

        var activeVirtualFolders = virtualFolderEntities.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var activeLinkIds = linkEntities.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var membership in virtualFolderLinkEntities
                     .Where(m => activeVirtualFolders.Contains(m.VirtualFolderId) && activeLinkIds.Contains(m.LinkId)))
        {
            backup.VirtualFolderLinks.Add(new BackupVirtualFolderLink
            {
                VirtualFolderId = membership.VirtualFolderId,
                LinkId = membership.LinkId,
                RefCount = Math.Max(1, membership.RefCount ?? 1),
                AddedAtUtc = FromDbDate(membership.AddedAtUtc),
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
                Link = ToRecord(entity, unionTags, virtualSnapshot),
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
            // Restoring a backup replaces the active library: old rows (including trash) are
            // physically removed inside this explicit bypass scope.
            using var bypass = _softDelete.BeginBypass();
            _fsql.Ado.Transaction(() =>
            {
                ct.ThrowIfCancellationRequested();

                _fsql.Delete<LinkTagEntity>().Where(lt => lt.LinkId != string.Empty).ExecuteAffrows();
                _fsql.Delete<VirtualFolderLinkEntity>().Where(v => v.VirtualFolderId != string.Empty).ExecuteAffrows();
                _fsql.Delete<LinkEntity>().DisableGlobalFilter(SoftDeleteFilter).Where(l => l.Id != string.Empty).ExecuteAffrows();
                _fsql.Delete<TagEntity>().Where(t => t.Id > 0).ExecuteAffrows();
                _fsql.Delete<FolderEntity>().DisableGlobalFilter(SoftDeleteFilter).Where(f => f.Id != string.Empty).ExecuteAffrows();
                _fsql.Delete<VirtualFolderEntity>().DisableGlobalFilter(SoftDeleteFilter).Where(f => f.Id != string.Empty).ExecuteAffrows();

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
                        ActivePathKey = key,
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

                // Restore virtual folder hierarchy (same parent-chain resolution as normal folders).
                var incomingVirtual = new Dictionary<string, BackupVirtualFolder>(StringComparer.Ordinal);
                foreach (var folder in backup.VirtualFolders ?? [])
                {
                    if (string.IsNullOrWhiteSpace(folder.Id) || string.IsNullOrWhiteSpace(folder.Name))
                        continue;
                    incomingVirtual[folder.Id] = folder;
                }

                var resolvedVirtual = new Dictionary<string, VirtualFolderEntity>(StringComparer.Ordinal);
                var resolvingVirtual = new HashSet<string>(StringComparer.Ordinal);
                var usedVirtualPathKeys = new HashSet<string>(StringComparer.Ordinal);

                VirtualFolderEntity ResolveVirtual(string id)
                {
                    if (resolvedVirtual.TryGetValue(id, out var existing))
                        return existing;
                    if (!resolvingVirtual.Add(id))
                        throw new InvalidDataException("The backup contains a virtual folder cycle.");
                    var source = incomingVirtual[id];
                    var parent = incomingVirtual.TryGetValue(source.ParentId, out var parentSource) && parentSource.Id != source.Id
                        ? ResolveVirtual(parentSource.Id)
                        : null;
                    var segments = new List<string>();
                    if (parent is not null)
                    {
                        var parentSegments = new List<string> { parent.Name };
                        var p = parent.ParentId;
                        var visited = new HashSet<string>(StringComparer.Ordinal) { parent.Id };
                        while (!string.IsNullOrEmpty(p) && visited.Add(p) && resolvedVirtual.TryGetValue(p, out var pp))
                        {
                            parentSegments.Insert(0, pp.Name);
                            p = pp.ParentId;
                        }
                        segments.AddRange(parentSegments);
                    }
                    segments.Add(source.Name.Trim());
                    var path = FolderPaths.ToDisplay(segments);
                    var key = FolderPaths.ToKey(segments);
                    if (!usedVirtualPathKeys.Add(key))
                        throw new InvalidDataException($"The backup contains duplicate virtual folder path: {path}");
                    var importedAt = source.ImportedAtUtc == default ? now : ToDbDate(source.ImportedAtUtc);
                    var entity = new VirtualFolderEntity
                    {
                        Id = source.Id,
                        ParentId = parent?.Id ?? string.Empty,
                        Name = source.Name.Trim(),
                        Path = path,
                        PathKey = key,
                        ActivePathKey = key,
                        Depth = segments.Count - 1,
                        SortOrder = source.SortOrder,
                        CreatedAtUtc = importedAt,
                        ImportedAtUtc = importedAt,
                        IncludeInTotalsAndAnalysis = source.IncludeInTotalsAndAnalysis,
                    };
                    resolvedVirtual[id] = entity;
                    resolvingVirtual.Remove(id);
                    return entity;
                }

                foreach (var folder in incomingVirtual.Values
                             .OrderBy(f => f.Depth)
                             .ThenBy(f => f.SortOrder)
                             .ThenBy(f => f.Name, StringComparer.Ordinal))
                    ResolveVirtual(folder.Id);

                foreach (var entity in resolvedVirtual.Values
                             .OrderBy(f => f.Depth)
                             .ThenBy(f => f.SortOrder)
                             .ThenBy(f => f.Name, StringComparer.Ordinal))
                {
                    _fsql.Insert(entity).ExecuteAffrows();
                }

                var incomingVirtualLinks = (backup.VirtualFolderLinks ?? [])
                    .GroupBy(l => l.LinkId, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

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

                    var backupLinkId = source.Id ?? string.Empty;
                    source.Id = string.IsNullOrWhiteSpace(source.Id) || !seenLinkIds.Add(source.Id)
                        ? Guid.NewGuid().ToString("N")
                        : source.Id;
                    if (!seenLinkIds.Contains(source.Id))
                        seenLinkIds.Add(source.Id);
                    source.VirtualFolderIds = [];
                    source.VirtualFolderPaths = [];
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

                    var membershipEntries = backupLinkId.Length > 0 &&
                                            incomingVirtualLinks.TryGetValue(backupLinkId, out var foundEntries)
                        ? foundEntries
                        : [];
                    var validMemberships = membershipEntries
                        .Where(m => resolvedVirtual.ContainsKey(m.VirtualFolderId))
                        .GroupBy(m => m.VirtualFolderId, StringComparer.Ordinal)
                        .Select(g => g.First())
                        .ToList();
                    if (validMemberships.Count == 0 && source.HasBaseReference == false)
                        source.HasBaseReference = true;
                    if (validMemberships.Count > 0 && source.ReferenceCount < 1)
                        source.ReferenceCount = 1;
                    _fsql.Insert(ToEntity(source)).ExecuteAffrows();

                    foreach (var membership in validMemberships)
                    {
                        _fsql.Insert(new VirtualFolderLinkEntity
                        {
                            VirtualFolderId = membership.VirtualFolderId,
                            LinkId = source.Id,
                            RefCount = Math.Max(1, membership.RefCount),
                            AddedAtUtc = membership.AddedAtUtc == default ? now : ToDbDate(membership.AddedAtUtc),
                        }).ExecuteAffrows();
                    }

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
                    ActivePathKey = key,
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
                var links = _fsql.Select<LinkEntity>()
                    .ToList()
                    .Where(l => l.FolderId is not null && folderIds.Contains(l.FolderId))
                    .ToList();
                var trashIds = new List<string>();
                foreach (var link in links)
                {
                    var next = link.HasBaseReference == false
                        ? Math.Max(0, link.ReferenceCount ?? 0)
                        : ReleaseReferencesCore(link, 1);
                    if (next <= 0)
                    {
                        _fsql.Update<LinkEntity>()
                            .Set(l => l.ReferenceCount, 0)
                            .Set(l => l.HasBaseReference, false)
                            .Where(l => l.Id == link.Id)
                            .ExecuteAffrows();
                        trashIds.Add(link.Id);
                        continue;
                    }

                    // The link is still referenced by a virtual folder (or another reference): detach
                    // only from the deleted normal folder and keep it active.
                    _fsql.Update<LinkEntity>()
                        .Set(l => l.FolderId, (string?)null)
                        .Set(l => l.FolderPath, string.Empty)
                        .Set(l => l.ReferenceCount, next)
                        .Set(l => l.HasBaseReference, false)
                        .Where(l => l.Id == link.Id)
                        .ExecuteAffrows();
                }

                // FreeSql AOP rewrites both DELETE statements into soft-delete UPDATEs sharing the
                // current write batch. Link/tag associations are kept so restored links keep tags.
                if (trashIds.Count > 0)
                    _fsql.Delete<LinkEntity>().Where(l => trashIds.Contains(l.Id)).ExecuteAffrows();
                _fsql.Delete<FolderEntity>().Where(f => folderIds.Contains(f.Id)).ExecuteAffrows();
                foldersDeleted = folderIds.Count;
                linksDeleted = trashIds.Count;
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
        IsDeleted = entity.IsDeleted,
        DeletedAtUtc = entity.DeletedAtUtc is null ? null : FromDbDate(entity.DeletedAtUtc.Value),
        DeletedBatchId = entity.DeletedBatchId ?? string.Empty,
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

            folder.ActivePathKey = folder.PathKey;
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
        => await ImportCoreAsync(bookmarks, folders, source: null, ct).ConfigureAwait(false);

    /// <summary>
    /// Imports one bookmark collection file. The file is tracked as a source so importing the same
    /// collection again recognises it, records a diff (added/removed/moved/renamed) and processes
    /// only newly added bookmarks and folders.
    /// </summary>
    public async Task<ImportResult> ImportFileAsync(
        IReadOnlyList<BookmarkEntry> bookmarks,
        IReadOnlyList<BookmarkFolder> folders,
        ImportSourceDescriptor source,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return await ImportCoreAsync(bookmarks, folders, source, ct).ConfigureAwait(false);
    }

    private async Task<ImportResult> ImportCoreAsync(
        IReadOnlyList<BookmarkEntry> bookmarks,
        IReadOnlyList<BookmarkFolder> folders,
        ImportSourceDescriptor? source,
        CancellationToken ct)
    {
        if (bookmarks.Count == 0 && folders.Count == 0)
            return new ImportResult(0, 0, 0);

        return await RunWriteAsync(() =>
        {
            var added = 0;
            var skipped = 0;
            var foldersAdded = 0;
            var now = DateTimeOffset.UtcNow;
            var nowDb = ToDbDate(now);
            var result = new ImportResult(bookmarks.Count, 0, 0, 0);
            var runId = source is null ? null : Guid.NewGuid().ToString("N");

            _fsql.Ado.Transaction(() =>
            {
                var folderState = new FolderWriteState(_fsql);
                var previousManifest = new ImportManifest();
                ImportSourceEntity? matchedSource = null;
                ImportManifest? manifest = null;
                if (source is not null)
                {
                    manifest = ImportTracking.BuildManifest(bookmarks, folders);
                    var existingSources = _fsql.Select<ImportSourceEntity>().ToList();
                    matchedSource = ImportTracking.FindMatchingSource(existingSources, source, manifest);
                    if (matchedSource is not null)
                        previousManifest = ImportTracking.DeserializeManifest(matchedSource.LastManifestJson);
                }

                var diff = source is null ? null : ImportTracking.BuildDiff(previousManifest, manifest!);
                HashSet<string>? addedUrls = null;
                if (diff is not null)
                {
                    addedUrls = diff.Added.Select(a => a.Url).ToHashSet(StringComparer.Ordinal);
                    var previousFolderKeys = previousManifest.Folders
                        .Select(f => f.Key)
                        .Where(k => !string.IsNullOrEmpty(k))
                        .ToHashSet(StringComparer.Ordinal);
                    var prunedTree = ImportTracking.PruneFolders(folders, previousFolderKeys);
                    folderState.MergeTree(prunedTree, nowDb, ref foldersAdded);
                }
                else
                {
                    folderState.MergeTree(folders, nowDb, ref foldersAdded);
                }

                var nextSortOrder = NextLinkSortOrder();
                var seen = new HashSet<string>(StringComparer.Ordinal);

                foreach (var bookmark in bookmarks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!UrlNormalizer.TryNormalize(bookmark.Url, out var normalized, out _))
                    {
                        skipped++;
                        continue;
                    }

                    if (!seen.Add(normalized))
                    {
                        skipped++;
                        continue;
                    }

                    // A recognised collection only processes bookmarks that are new compared with
                    // its previous manifest; removed/moved/renamed entries are recorded in the diff
                    // but never modify existing library data.
                    if (addedUrls is not null && !addedUrls.Contains(normalized))
                    {
                        skipped++;
                        continue;
                    }

                    if (ExistsByNormalizedUrl(normalized, excludingId: null))
                    {
                        skipped++;
                        continue;
                    }

                    var link = LinkFactory.FromBookmark(bookmark);
                    var segments = ImportTracking.ResolveEntrySegments(bookmark);
                    var folder = folderState.EnsureChain(segments, nowDb);
                    link.FolderId = folder?.Id ?? string.Empty;
                    link.FolderPath = folder?.Path ?? string.Empty;
                    link.SortOrder = nextSortOrder++;
                    link.ImportedAtUtc = now;
                    link.ImportRunId = runId ?? string.Empty;
                    _fsql.Insert(ToEntity(link)).ExecuteAffrows();

                    var tags = TagNormalizer.Normalize(bookmark.Tags);
                    if (tags.Count > 0)
                        ReplaceTagsCore(link.Id, TagSources.Imported, tags);
                    added++;
                }

                if (source is not null)
                {
                    var isNewSource = matchedSource is null;
                    var entity = matchedSource ?? new ImportSourceEntity
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        CreatedAtUtc = nowDb,
                    };
                    var fileName = string.IsNullOrWhiteSpace(source.FileName)
                        ? Path.GetFileName(source.FilePath)
                        : source.FileName;
                    if (string.IsNullOrWhiteSpace(fileName))
                        fileName = "bookmarks";
                    if (isNewSource)
                        entity.Name = fileName.Trim();
                    entity.Browser = (source.Browser ?? string.Empty).Trim();
                    entity.SourceFile = string.IsNullOrWhiteSpace(source.FilePath) ? fileName : source.FilePath.Trim();
                    entity.LastImportedAtUtc = nowDb;
                    entity.ImportCount++;
                    entity.BookmarkCount = manifest!.Bookmarks.Count;
                    entity.FolderCount = manifest.Folders.Count;
                    entity.LastManifestJson = ImportTracking.SerializeManifest(manifest);
                    if (isNewSource)
                        _fsql.Insert(entity).ExecuteAffrows();
                    else
                        _fsql.Update<ImportSourceEntity>().SetSource(entity).ExecuteAffrows();

                    var run = new ImportRunEntity
                    {
                        Id = runId!,
                        SourceId = entity.Id,
                        SourceFile = entity.SourceFile,
                        Browser = entity.Browser,
                        ImportedAtUtc = nowDb,
                        Total = bookmarks.Count,
                        Added = added,
                        Skipped = skipped,
                        FoldersAdded = foldersAdded,
                        IsRecognizedSource = !isNewSource,
                        ImportIndex = entity.ImportCount,
                        DiffJson = ImportTracking.SerializeDiff(diff!),
                        CreatedFolderIdsJson = JsonSerializer.Serialize(folderState.CreatedFolderIds),
                        PreviousManifestJson = ImportTracking.SerializeManifest(previousManifest),
                    };
                    _fsql.Insert(run).ExecuteAffrows();

                    result = new ImportResult(bookmarks.Count, added, skipped, foldersAdded)
                    {
                        SourceId = entity.Id,
                        RunId = run.Id,
                        SourceName = entity.Name,
                        IsRecognizedSource = !isNewSource,
                        Diff = diff,
                    };
                }
                else
                {
                    result = new ImportResult(bookmarks.Count, added, skipped, foldersAdded);
                }
            });

            return result;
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
                if (folder is not null && entity.HasBaseReference == false)
                {
                    entity.HasBaseReference = true;
                    entity.ReferenceCount = Math.Max(0, entity.ReferenceCount ?? 0) + 1;
                }

                entity.Url = uri.ToString();
                entity.NormalizedUrl = normalized;
                entity.ActiveUrlKey = normalized;
                var trimmedTitle = title.Trim();
                if (!string.Equals(entity.Title, trimmedTitle, StringComparison.Ordinal))
                    entity.TitleCustomized = true;
                entity.Title = trimmedTitle;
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

    /// <summary>
    /// Archives or unarchives a link. Archived links stay in the library (unlike deleted links)
    /// and are only hidden from the regular library views.
    /// </summary>
    public async Task SetArchivedAsync(string id, bool isArchived, CancellationToken ct = default)
    {
        await RunWriteAsync(() =>
        {
            DateTime? archivedAt = isArchived ? DateTime.UtcNow : null;
            _fsql.Update<LinkEntity>()
                .Set(l => l.IsArchived, isArchived)
                .Set(l => l.ArchivedAtUtc, archivedAt)
                .Where(l => l.Id == id)
                .ExecuteAffrows();
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Manual sorting
    // ---------------------------------------------------------------------

    /// <summary>
    /// Reorders a visible subset of links for manual sorting. The subset occupies the same slots in
    /// the global manual order and is reassigned in the given order; every other active link keeps
    /// its relative position. Manual orders are then renumbered consecutively. Returns false when
    /// the subset does not match active links.
    /// </summary>
    public async Task<bool> ReorderLinksAsync(IReadOnlyList<string> newVisibleOrder, CancellationToken ct = default)
    {
        var ordered = newVisibleOrder.Distinct(StringComparer.Ordinal).ToList();
        if (ordered.Count < 2)
            return false;

        return await RunWriteAsync(() =>
        {
            var changed = false;
            _fsql.Ado.Transaction(() =>
            {
                var active = _fsql.Select<LinkEntity>().ToList();
                var sequence = active
                    .OrderBy(l => l.ManualOrder ?? l.SortOrder ?? 0)
                    .ThenBy(l => l.SortOrder ?? 0)
                    .ThenBy(l => l.ImportedAtUtc)
                    .ThenBy(l => l.Id, StringComparer.Ordinal)
                    .ToList();
                var byId = sequence.ToDictionary(l => l.Id, StringComparer.Ordinal);
                if (ordered.Any(id => !byId.ContainsKey(id)))
                    return;

                var wanted = ordered.ToHashSet(StringComparer.Ordinal);
                var slots = new List<int>();
                for (var i = 0; i < sequence.Count; i++)
                {
                    if (wanted.Contains(sequence[i].Id))
                        slots.Add(i);
                }

                for (var i = 0; i < ordered.Count; i++)
                    sequence[slots[i]] = byId[ordered[i]];

                for (var i = 0; i < sequence.Count; i++)
                {
                    if (sequence[i].ManualOrder == i)
                        continue;
                    sequence[i].ManualOrder = i;
                    _fsql.Update<LinkEntity>()
                        .Set(l => l.ManualOrder, i)
                        .Where(l => l.Id == sequence[i].Id)
                        .ExecuteAffrows();
                    changed = true;
                }
            });
            return changed;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Persists the result of a link health check on the link row.</summary>
    public async Task UpdateLinkCheckAsync(
        string id,
        LinkHealthStatus status,
        int httpStatusCode,
        string error,
        DateTimeOffset checkedAtUtc,
        CancellationToken ct = default)
    {
        await RunWriteAsync(() =>
        {
            _fsql.Update<LinkEntity>()
                .Set(l => l.LinkHealthStatus, (int)status)
                .Set(l => l.LinkHealthHttpStatus, httpStatusCode)
                .Set(l => l.LinkHealthError, string.IsNullOrEmpty(error) ? null : error)
                .Set(l => l.LinkHealthCheckedAtUtc, ToDbDate(checkedAtUtc))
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
                // Explicit global delete releases every virtual folder membership first, then moves
                // the link to the trash via the soft-delete AOP. Tags stay for restoration.
                _fsql.Delete<VirtualFolderLinkEntity>().Where(m => idList.Contains(m.LinkId)).ExecuteAffrows();
                _fsql.Update<LinkEntity>()
                    .Set(l => l.ReferenceCount, 0)
                    .Set(l => l.HasBaseReference, false)
                    .Where(l => idList.Contains(l.Id))
                    .ExecuteAffrows();
                _fsql.Delete<LinkEntity>().Where(l => idList.Contains(l.Id)).ExecuteAffrows();
            });
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Batch operations for selected links
    // ---------------------------------------------------------------------

    /// <summary>Moves the given active links into a folder (null or empty means unfiled).</summary>
    public async Task<int> MoveLinksAsync(IEnumerable<string> ids, string? folderId, CancellationToken ct = default)
    {
        var idList = ids.Distinct(StringComparer.Ordinal).ToList();
        if (idList.Count == 0)
            return 0;

        return await RunWriteAsync(() =>
        {
            var moved = 0;
            _fsql.Ado.Transaction(() =>
            {
                FolderEntity? folder = null;
                if (!string.IsNullOrEmpty(folderId))
                {
                    folder = _fsql.Select<FolderEntity>().Where(f => f.Id == folderId).First()
                        ?? throw new InvalidOperationException("FOLDER_NOT_FOUND");
                }

                var links = _fsql.Select<LinkEntity>().Where(l => idList.Contains(l.Id)).ToList();
                foreach (var link in links)
                {
                    var baseRef = link.HasBaseReference ?? true;
                    var refCount = link.ReferenceCount ?? (baseRef ? 1 : 0);
                    // Moving a virtual-only link into a normal folder (or explicitly to unfiled)
                    // gives it its own library reference in addition to virtual folder shares.
                    if (!baseRef)
                    {
                        baseRef = true;
                        refCount = Math.Max(0, refCount) + 1;
                    }

                    _fsql.Update<LinkEntity>()
                        .Set(l => l.FolderId, folder is null ? null : folder.Id)
                        .Set(l => l.FolderPath, folder?.Path ?? string.Empty)
                        .Set(l => l.ReferenceCount, refCount)
                        .Set(l => l.HasBaseReference, baseRef)
                        .Where(l => l.Id == link.Id)
                        .ExecuteAffrows();
                    moved++;
                }
            });
            return moved;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Adds tags as manual tags to every active link in the selection.</summary>
    public async Task<int> AddTagsToLinksAsync(IEnumerable<string> ids, IEnumerable<string> tags, CancellationToken ct = default)
    {
        var idList = ids.Distinct(StringComparer.Ordinal).ToList();
        var tagList = TagNormalizer.Normalize(tags, maxTags: 24);
        if (idList.Count == 0 || tagList.Count == 0)
            return 0;

        return await RunWriteAsync(() =>
        {
            var affected = 0;
            _fsql.Ado.Transaction(() =>
            {
                var activeIds = _fsql.Select<LinkEntity>()
                    .Where(l => idList.Contains(l.Id))
                    .ToList(l => l.Id);
                if (activeIds.Count == 0)
                    return;

                var tagIds = tagList.Select(EnsureTagId).ToList();
                var existingManual = _fsql.Select<LinkTagEntity>()
                    .Where(lt => activeIds.Contains(lt.LinkId) && tagIds.Contains(lt.TagId) && lt.Source == TagSources.Manual)
                    .ToList()
                    .Select(lt => (lt.LinkId, lt.TagId))
                    .ToHashSet();
                foreach (var linkId in activeIds)
                {
                    foreach (var tagId in tagIds)
                    {
                        if (!existingManual.Add((linkId, tagId)))
                            continue;
                        _fsql.Insert(new LinkTagEntity { LinkId = linkId, TagId = tagId, Source = TagSources.Manual })
                            .ExecuteAffrows();
                    }
                }
                affected = activeIds.Count;
            });
            return affected;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Removes the named tags from every active link in the selection, regardless of tag source.</summary>
    public async Task<int> RemoveTagsFromLinksAsync(IEnumerable<string> ids, IEnumerable<string> tags, CancellationToken ct = default)
    {
        var idList = ids.Distinct(StringComparer.Ordinal).ToList();
        var normalizedNames = TagNormalizer.Normalize(tags, maxTags: 24)
            .Select(t => t.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (idList.Count == 0 || normalizedNames.Count == 0)
            return 0;

        return await RunWriteAsync(() =>
        {
            var affected = 0;
            _fsql.Ado.Transaction(() =>
            {
                var tagIds = _fsql.Select<TagEntity>()
                    .Where(t => normalizedNames.Contains(t.NormalizedName))
                    .ToList(t => t.Id);
                if (tagIds.Count == 0)
                    return;

                var linkIds = _fsql.Select<LinkTagEntity>()
                    .Where(lt => idList.Contains(lt.LinkId) && tagIds.Contains(lt.TagId))
                    .ToList(lt => lt.LinkId)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (linkIds.Count == 0)
                    return;

                // Orphan tag rows are intentionally kept; CompactAsync cleans them up.
                _fsql.Delete<LinkTagEntity>()
                    .Where(lt => idList.Contains(lt.LinkId) && tagIds.Contains(lt.TagId))
                    .ExecuteAffrows();
                affected = linkIds.Count;
            });
            return affected;
        }, ct).ConfigureAwait(false);
    }

    public async Task SetAnalysisStateAsync(string id, AnalysisStatus status, string error = "", CancellationToken ct = default)
    {
        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                _fsql.Update<LinkEntity>()
                    .Set(l => l.AnalysisStatus, (int)status)
                    .Set(l => l.AnalysisError, error)
                    .Where(l => l.Id == id)
                    .ExecuteAffrows();

                if (status == AnalysisStatus.Failed)
                {
                    _fsql.Insert(new AnalysisHistoryEntity
                    {
                        LinkId = id,
                        CreatedAtUtc = DateTime.UtcNow,
                        Succeeded = false,
                        Error = error,
                    }).ExecuteAffrows();
                }
            });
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

                _fsql.Insert(new AnalysisHistoryEntity
                {
                    LinkId = linkId,
                    CreatedAtUtc = DateTime.UtcNow,
                    Succeeded = true,
                    ProviderName = providerName,
                    Model = model,
                    Summary = summary.Trim(),
                    Category = category.Trim(),
                    TagsJson = JsonSerializer.Serialize(tags),
                }).ExecuteAffrows();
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
        var languages = (info.Languages ?? [])
            .Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Bytes > 0)
            .OrderByDescending(l => l.Bytes)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var languagesJson = JsonSerializer.Serialize(languages);
        var primaryLanguage = !string.IsNullOrWhiteSpace(info.Language)
            ? info.Language
            : languages.FirstOrDefault()?.Name ?? string.Empty;
        var ghTags = new List<string> { "github" };
        if (!string.IsNullOrWhiteSpace(primaryLanguage))
            ghTags.Add(primaryLanguage);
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
                entity.GitHubLanguage = primaryLanguage;
                entity.GitHubLanguagesJson = languagesJson;
                entity.GitHubTopicsJson = topicsJson;
                entity.GitHubLicense = info.License;
                entity.GitHubHomepage = info.Homepage;
                entity.GitHubDefaultBranch = info.DefaultBranch;
                entity.GitHubHtmlUrl = info.HtmlUrl;
                entity.GitHubArchived = info.Archived;
                entity.GitHubSyncedAtUtc = DateTime.UtcNow;
                entity.GitHubLatestReleaseTag = info.LatestReleaseTag;
                entity.GitHubLatestReleaseAtUtc = info.LatestReleaseAtUtc is null ? null : ToDbDate(info.LatestReleaseAtUtc.Value);
                entity.GitHubLatestTag = info.LatestTag;
                entity.GitHubLatestTagAtUtc = info.LatestTagAtUtc is null ? null : ToDbDate(info.LatestTagAtUtc.Value);
                entity.GitHubLatestCommitAtUtc = info.LatestCommitAtUtc is null ? null : ToDbDate(info.LatestCommitAtUtc.Value);
                entity.GitHubLatestCommitSha = info.LatestCommitSha;
                entity.GitHubDmca = false;
                if (entity.AnalysisStatus == (int)AnalysisStatus.Skipped)
                    entity.AnalysisStatus = (int)AnalysisStatus.New;
                _fsql.Update<LinkEntity>().SetSource(entity).ExecuteAffrows();

                ReplaceTagsCore(linkId, TagSources.GitHub, normalizedTags);
            });
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Marks a link as blocked by a GitHub DMCA takedown: skips LLM analysis, keeps all existing tags
    /// and ensures the "DMCA" tag is attached without removing any other tag.
    /// </summary>
    public async Task MarkGitHubDmcaAsync(string linkId, CancellationToken ct = default)
    {
        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                var entity = _fsql.Select<LinkEntity>().Where(l => l.Id == linkId).First();
                if (entity is null)
                    return;

                entity.GitHubDmca = true;
                entity.AnalysisStatus = (int)AnalysisStatus.Skipped;
                entity.AnalysisError = string.Empty;
                _fsql.Update<LinkEntity>().SetSource(entity).ExecuteAffrows();

                var tagId = EnsureTagId("DMCA");
                var exists = _fsql.Select<LinkTagEntity>()
                    .Where(lt => lt.LinkId == linkId && lt.TagId == tagId)
                    .Count() > 0;
                if (!exists)
                {
                    _fsql.Insert(new LinkTagEntity
                    {
                        LinkId = linkId,
                        TagId = tagId,
                        Source = TagSources.GitHub,
                    }).ExecuteAffrows();
                }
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
    // Trash: restore, permanent purge and compaction
    // ---------------------------------------------------------------------

    /// <summary>Restores soft-deleted links from the trash. Links with a duplicate active URL or a deleted folder are skipped.</summary>
    public async Task<RestoreLinksResult> RestoreLinksAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var idList = ids.Distinct(StringComparer.Ordinal).ToList();
        if (idList.Count == 0)
            return new RestoreLinksResult(0, 0);

        return await RunWriteAsync(() =>
        {
            var restored = 0;
            var skipped = 0;
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<LinkEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(l => idList.Contains(l.Id) && l.IsDeleted)
                    .ToList();
                var byId = entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
                var deletedFolderIds = _fsql.Select<FolderEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(f => f.IsDeleted)
                    .ToList(f => f.Id)
                    .ToHashSet(StringComparer.Ordinal);

                foreach (var id in idList)
                {
                    if (!byId.TryGetValue(id, out var entity))
                    {
                        skipped++;
                        continue;
                    }
                    if (!string.IsNullOrEmpty(entity.FolderId) && deletedFolderIds.Contains(entity.FolderId))
                    {
                        // Restore the containing folder instead; its restore brings back its links.
                        skipped++;
                        continue;
                    }
                    if (ExistsByNormalizedUrl(entity.NormalizedUrl, excludingId: null))
                    {
                        skipped++;
                        continue;
                    }

                    entity.IsDeleted = false;
                    entity.DeletedAtUtc = null;
                    entity.DeletedBatchId = null;
                    entity.ActiveUrlKey = entity.NormalizedUrl;
                    entity.HasBaseReference = true;
                    entity.ReferenceCount = 1 + (int)_fsql.Select<VirtualFolderLinkEntity>()
                        .Where(m => m.LinkId == entity.Id)
                        .Count();
                    _fsql.Update<LinkEntity>()
                        .DisableGlobalFilter(SoftDeleteFilter)
                        .SetSource(entity)
                        .Where(l => l.Id == entity.Id)
                        .ExecuteAffrows();
                    restored++;
                }
            });
            return new RestoreLinksResult(restored, skipped);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores a deleted folder, the folders deleted with it in the same batch and the links that
    /// were inside them. Fails with DUPLICATE_FOLDER when an active folder already uses the path.
    /// </summary>
    public async Task<RestoreFolderResult> RestoreFolderAsync(string folderId, CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            var foldersRestored = 0;
            var linksRestored = 0;
            var linksSkipped = 0;
            _fsql.Ado.Transaction(() =>
            {
                var allFolders = _fsql.Select<FolderEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .ToList();
                var target = allFolders.FirstOrDefault(f =>
                                string.Equals(f.Id, folderId, StringComparison.Ordinal) &&
                                f.IsDeleted &&
                                !string.Equals(f.DeletedBatchId ?? string.Empty, VirtualConversionBatchId, StringComparison.Ordinal))
                            ?? throw new InvalidOperationException("FOLDER_NOT_FOUND");

                var subtree = new HashSet<string>(StringComparer.Ordinal);
                var pending = new Stack<string>();
                pending.Push(target.Id);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    if (!subtree.Add(current))
                        continue;
                    foreach (var child in allFolders.Where(f => string.Equals(f.ParentId, current, StringComparison.Ordinal)))
                        pending.Push(child.Id);
                }

                var batchId = target.DeletedBatchId ?? string.Empty;
                var toRestore = allFolders
                    .Where(f => subtree.Contains(f.Id) && f.IsDeleted &&
                                string.Equals(f.DeletedBatchId ?? string.Empty, batchId, StringComparison.Ordinal))
                    .ToList();
                if (toRestore.All(f => !string.Equals(f.Id, folderId, StringComparison.Ordinal)))
                    toRestore.Add(target);

                var activePathKeys = allFolders
                    .Where(f => !f.IsDeleted)
                    .Select(f => f.PathKey)
                    .ToHashSet(StringComparer.Ordinal);
                var restoreKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var folder in toRestore)
                {
                    if (activePathKeys.Contains(folder.PathKey) || !restoreKeys.Add(folder.PathKey))
                        throw new InvalidOperationException("DUPLICATE_FOLDER");
                }

                var restoredFolderIds = toRestore.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var folder in toRestore.OrderBy(f => f.Depth))
                {
                    folder.IsDeleted = false;
                    folder.DeletedAtUtc = null;
                    folder.DeletedBatchId = null;
                    folder.ActivePathKey = folder.PathKey;
                    _fsql.Update<FolderEntity>()
                        .DisableGlobalFilter(SoftDeleteFilter)
                        .SetSource(folder)
                        .Where(f => f.Id == folder.Id)
                        .ExecuteAffrows();
                    foldersRestored++;
                }

                var links = _fsql.Select<LinkEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(l => l.IsDeleted)
                    .ToList()
                    .Where(l => l.FolderId is not null &&
                                restoredFolderIds.Contains(l.FolderId) &&
                                string.Equals(l.DeletedBatchId ?? string.Empty, batchId, StringComparison.Ordinal))
                    .ToList();

                foreach (var link in links)
                {
                    if (ExistsByNormalizedUrl(link.NormalizedUrl, excludingId: null))
                    {
                        linksSkipped++;
                        continue;
                    }
                    link.IsDeleted = false;
                    link.DeletedAtUtc = null;
                    link.DeletedBatchId = null;
                    link.ActiveUrlKey = link.NormalizedUrl;
                    link.HasBaseReference = true;
                    link.ReferenceCount = 1 + (int)_fsql.Select<VirtualFolderLinkEntity>()
                        .Where(m => m.LinkId == link.Id)
                        .Count();
                    _fsql.Update<LinkEntity>()
                        .DisableGlobalFilter(SoftDeleteFilter)
                        .SetSource(link)
                        .Where(l => l.Id == link.Id)
                        .ExecuteAffrows();
                    linksRestored++;
                }
            });
            return new RestoreFolderResult(foldersRestored, linksRestored, linksSkipped);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Permanently removes one deleted link (explicit purge; bypasses the soft-delete AOP).</summary>
    public async Task<bool> PurgeLinkAsync(string id, CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            using var bypass = _softDelete.BeginBypass();
            var purged = false;
            _fsql.Ado.Transaction(() =>
            {
                var entity = _fsql.Select<LinkEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(l => l.Id == id && l.IsDeleted)
                    .First();
                if (entity is null)
                    return;
                _fsql.Delete<LinkTagEntity>().Where(lt => lt.LinkId == id).ExecuteAffrows();
                _fsql.Delete<VirtualFolderLinkEntity>().Where(m => m.LinkId == id).ExecuteAffrows();
                _fsql.Delete<LinkEntity>().DisableGlobalFilter(SoftDeleteFilter).Where(l => l.Id == id).ExecuteAffrows();
                purged = true;
            });
            return purged;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Permanently removes one deleted folder subtree and the deleted links inside it.</summary>
    public async Task<bool> PurgeFolderAsync(string folderId, CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            using var bypass = _softDelete.BeginBypass();
            var purged = false;
            _fsql.Ado.Transaction(() =>
            {
                var allFolders = _fsql.Select<FolderEntity>().DisableGlobalFilter(SoftDeleteFilter).ToList();
                var target = allFolders.FirstOrDefault(f =>
                    string.Equals(f.Id, folderId, StringComparison.Ordinal) && f.IsDeleted);
                if (target is null)
                    return;

                var folderIds = GetDescendantIds(allFolders, folderId);
                folderIds.Add(folderId);
                var linkIds = _fsql.Select<LinkEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(l => l.IsDeleted)
                    .ToList(l => new { l.Id, l.FolderId })
                    .Where(l => l.FolderId is not null && folderIds.Contains(l.FolderId))
                    .Select(l => l.Id)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (linkIds.Count > 0)
                {
                    _fsql.Delete<LinkTagEntity>().Where(lt => linkIds.Contains(lt.LinkId)).ExecuteAffrows();
                    _fsql.Delete<VirtualFolderLinkEntity>().Where(m => linkIds.Contains(m.LinkId)).ExecuteAffrows();
                    _fsql.Delete<LinkEntity>().DisableGlobalFilter(SoftDeleteFilter).Where(l => linkIds.Contains(l.Id)).ExecuteAffrows();
                }

                var deletedFolderIds = allFolders
                    .Where(f => folderIds.Contains(f.Id) && f.IsDeleted)
                    .Select(f => f.Id)
                    .ToList();
                if (deletedFolderIds.Count > 0)
                {
                    _fsql.Delete<FolderEntity>()
                        .DisableGlobalFilter(SoftDeleteFilter)
                        .Where(f => deletedFolderIds.Contains(f.Id))
                        .ExecuteAffrows();
                }
                purged = true;
            });
            return purged;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Explicit database compaction: permanently removes everything in the trash, drops orphan
    /// tags/associations and VACUUMs the SQLite database to reclaim disk space.
    /// </summary>
    public async Task<CompactResult> CompactAsync(CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            using var bypass = _softDelete.BeginBypass();
            var sizeBefore = GetDatabaseSizeBytes();
            var linksPurged = 0;
            var foldersPurged = 0;
            var tagsPurged = 0;

            _fsql.Ado.Transaction(() =>
            {
                var deletedLinkIds = _fsql.Select<LinkEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(l => l.IsDeleted)
                    .ToList(l => l.Id);
                if (deletedLinkIds.Count > 0)
                {
                    _fsql.Delete<LinkTagEntity>().Where(lt => deletedLinkIds.Contains(lt.LinkId)).ExecuteAffrows();
                    linksPurged = _fsql.Delete<LinkEntity>()
                        .DisableGlobalFilter(SoftDeleteFilter)
                        .Where(l => l.IsDeleted)
                        .ExecuteAffrows();
                }

                foldersPurged = _fsql.Delete<FolderEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(f => f.IsDeleted)
                    .ExecuteAffrows();
                foldersPurged += _fsql.Delete<VirtualFolderEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(f => f.IsDeleted)
                    .ExecuteAffrows();

                // Remove virtual folder memberships pointing at no remaining link/folder.
                var remainingLinkIds = _fsql.Select<LinkEntity>().ToList(l => l.Id).ToHashSet(StringComparer.Ordinal);
                var remainingVirtualFolderIds = _fsql.Select<VirtualFolderEntity>().ToList(f => f.Id).ToHashSet(StringComparer.Ordinal);
                var orphanMemberships = _fsql.Select<VirtualFolderLinkEntity>()
                    .ToList()
                    .Where(m => !remainingLinkIds.Contains(m.LinkId) || !remainingVirtualFolderIds.Contains(m.VirtualFolderId))
                    .ToList();
                foreach (var orphan in orphanMemberships)
                {
                    _fsql.Delete<VirtualFolderLinkEntity>()
                        .Where(m => m.VirtualFolderId == orphan.VirtualFolderId && m.LinkId == orphan.LinkId)
                        .ExecuteAffrows();
                }

                // Remove tag associations that point at no remaining link.
                var activeLinkIds = _fsql.Select<LinkEntity>().ToList(l => l.Id).ToHashSet(StringComparer.Ordinal);
                var orphanAssignments = _fsql.Select<LinkTagEntity>()
                    .ToList()
                    .Where(lt => !activeLinkIds.Contains(lt.LinkId))
                    .ToList();
                foreach (var orphan in orphanAssignments)
                {
                    _fsql.Delete<LinkTagEntity>()
                        .Where(lt => lt.LinkId == orphan.LinkId && lt.TagId == orphan.TagId && lt.Source == orphan.Source)
                        .ExecuteAffrows();
                }

                var usedTagIds = _fsql.Select<LinkTagEntity>().ToList(lt => lt.TagId).Distinct().ToList();
                if (usedTagIds.Count == 0)
                    tagsPurged = _fsql.Delete<TagEntity>().Where(t => t.Id > 0).ExecuteAffrows();
                else
                    tagsPurged = _fsql.Delete<TagEntity>().Where(t => !usedTagIds.Contains(t.Id)).ExecuteAffrows();

                // Explicit user-initiated compaction also purges soft-deleted sync sources/items.
                _fsql.Delete<SyncItemEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(i => i.IsDeleted)
                    .ExecuteAffrows();
                _fsql.Delete<SyncSourceEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Where(s => s.IsDeleted)
                    .ExecuteAffrows();
            });

            _fsql.Ado.ExecuteNonQuery("PRAGMA wal_checkpoint(TRUNCATE);");
            _fsql.Ado.ExecuteNonQuery("VACUUM;");
            var sizeAfter = GetDatabaseSizeBytes();
            return new CompactResult(linksPurged, foldersPurged, tagsPurged, sizeBefore, sizeAfter);
        }, ct).ConfigureAwait(false);
    }

    private long GetDatabaseSizeBytes()
    {
        long total = 0;
        foreach (var path in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
        {
            var info = new FileInfo(path);
            if (info.Exists)
                total += info.Length;
        }
        return total;
    }

    // ---------------------------------------------------------------------
    // History: LLM analyses and page metadata snapshots
    // ---------------------------------------------------------------------

    public async Task<IReadOnlyList<AnalysisHistoryRecord>> GetAnalysisHistoryAsync(string linkId, CancellationToken ct = default)
    {
        var entities = await _fsql.Select<AnalysisHistoryEntity>()
            .Where(h => h.LinkId == linkId)
            .OrderByDescending(h => h.CreatedAtUtc)
            .OrderByDescending(h => h.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(e => new AnalysisHistoryRecord
        {
            Id = e.Id,
            LinkId = e.LinkId,
            CreatedAtUtc = FromDbDate(e.CreatedAtUtc),
            Succeeded = e.Succeeded,
            ProviderName = e.ProviderName,
            Model = e.Model,
            Summary = e.Summary,
            Category = e.Category,
            Tags = DeserializeTopics(e.TagsJson),
            Error = e.Error,
        }).ToList();
    }

    /// <summary>Re-applies a previous successful LLM result to its link (without adding a new history row).</summary>
    public async Task<bool> ApplyAnalysisHistoryAsync(long historyId, CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            var applied = false;
            _fsql.Ado.Transaction(() =>
            {
                var history = _fsql.Select<AnalysisHistoryEntity>().Where(h => h.Id == historyId).First();
                if (history is null || !history.Succeeded)
                    return;
                var linkExists = _fsql.Select<LinkEntity>().Where(l => l.Id == history.LinkId).Count() > 0;
                if (!linkExists)
                    return;

                var tags = TagNormalizer.Normalize(DeserializeTopics(history.TagsJson));
                _fsql.Update<LinkEntity>()
                    .Set(l => l.Summary, history.Summary)
                    .Set(l => l.Category, history.Category)
                    .Set(l => l.AnalysisStatus, (int)AnalysisStatus.Done)
                    .Set(l => l.AnalysisError, string.Empty)
                    .Set(l => l.AnalyzedAtUtc, history.CreatedAtUtc)
                    .Set(l => l.AnalysisProviderName, history.ProviderName)
                    .Set(l => l.AnalysisModel, history.Model)
                    .Where(l => l.Id == history.LinkId)
                    .ExecuteAffrows();
                ReplaceTagsCore(history.LinkId, TagSources.Llm, tags);
                applied = true;
            });
            return applied;
        }, ct).ConfigureAwait(false);
    }

    public async Task<long> AddPageSnapshotAsync(string linkId, string url, PageMetadata page, CancellationToken ct = default)
    {
        var entity = new PageSnapshotEntity
        {
            LinkId = linkId,
            Url = url,
            Title = page.Title,
            Description = page.Description,
            SiteName = page.SiteName,
            Excerpt = page.Excerpt,
            Content = page.Content,
            FetchMethod = PageFetchMethods.Normalize(page.FetchMethod),
            FetchedAtUtc = DateTime.UtcNow,
        };

        return await RunWriteAsync(() =>
        {
            entity.Id = _fsql.Insert(entity).ExecuteIdentity();
            return entity.Id;
        }, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PageSnapshotRecord>> GetPageSnapshotsAsync(string linkId, CancellationToken ct = default)
    {
        var entities = await _fsql.Select<PageSnapshotEntity>()
            .Where(p => p.LinkId == linkId)
            .OrderByDescending(p => p.FetchedAtUtc)
            .OrderByDescending(p => p.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(e => new PageSnapshotRecord
        {
            Id = e.Id,
            LinkId = e.LinkId,
            Url = e.Url,
            Title = e.Title,
            Description = e.Description,
            SiteName = e.SiteName,
            Excerpt = e.Excerpt,
            Content = e.Content ?? string.Empty,
            FetchMethod = PageFetchMethods.Normalize(e.FetchMethod),
            FetchedAtUtc = FromDbDate(e.FetchedAtUtc),
        }).ToList();
    }

    // ---------------------------------------------------------------------
    // Undo a tracked import run
    // ---------------------------------------------------------------------

    /// <summary>
    /// Undoes a tracked import run: links added by that run are soft-deleted (moved to the trash),
    /// folders created by the run that are now empty are soft-deleted, and the collection manifest
    /// is rolled back when this was the latest active run of its source.
    /// </summary>
    public async Task<UndoImportResult> UndoImportRunAsync(string runId, CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            var linksRemoved = 0;
            var foldersRemoved = 0;
            var alreadyUndone = false;
            var manifestRestored = false;

            _fsql.Ado.Transaction(() =>
            {
                var run = _fsql.Select<ImportRunEntity>().Where(r => r.Id == runId).First()
                    ?? throw new InvalidOperationException("IMPORT_RUN_NOT_FOUND");
                if (run.UndoneAtUtc is not null)
                {
                    alreadyUndone = true;
                    return;
                }

                var importRunId = run.Id;
                var linkIds = _fsql.Select<LinkEntity>()
                    .Where(l => l.ImportRunId == importRunId)
                    .ToList(l => l.Id);
                if (linkIds.Count > 0)
                {
                    _fsql.Delete<VirtualFolderLinkEntity>().Where(m => linkIds.Contains(m.LinkId)).ExecuteAffrows();
                    // Soft delete through the FreeSql AOP; the whole undo shares one DeletedBatchId.
                    linksRemoved = _fsql.Delete<LinkEntity>().Where(l => linkIds.Contains(l.Id)).ExecuteAffrows();
                }

                var createdFolderIds = DeserializeTopics(run.CreatedFolderIdsJson);
                if (createdFolderIds.Count > 0)
                {
                    var activeFolders = _fsql.Select<FolderEntity>().ToList();
                    var activeLinks = _fsql.Select<LinkEntity>().ToList(l => new { l.FolderId }).ToList();
                    var foldersWithLinks = activeLinks
                        .Where(l => !string.IsNullOrEmpty(l.FolderId))
                        .Select(l => l.FolderId!)
                        .ToHashSet(StringComparer.Ordinal);
                    var toRemove = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var folderId in createdFolderIds
                                 .Select(id => activeFolders.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal)))
                                 .Where(f => f is not null)
                                 .Select(f => f!)
                                 .OrderByDescending(f => f.Depth))
                    {
                        var hasLinks = foldersWithLinks.Contains(folderId.Id);
                        var hasChildren = activeFolders.Any(f =>
                            string.Equals(f.ParentId, folderId.Id, StringComparison.Ordinal) && !toRemove.Contains(f.Id));
                        if (!hasLinks && !hasChildren)
                            toRemove.Add(folderId.Id);
                    }

                    if (toRemove.Count > 0)
                    {
                        foldersRemoved = _fsql.Delete<FolderEntity>()
                            .Where(f => toRemove.Contains(f.Id))
                            .ExecuteAffrows();
                    }
                }

                // Roll back the collection manifest only when no newer active run exists for the source.
                var source = _fsql.Select<ImportSourceEntity>().Where(s => s.Id == run.SourceId).First();
                if (source is not null)
                {
                    var latestActive = _fsql.Select<ImportRunEntity>()
                        .Where(r => r.SourceId == run.SourceId && r.UndoneAtUtc == null && r.Id != run.Id)
                        .ToList()
                        .OrderByDescending(r => r.ImportIndex)
                        .ThenByDescending(r => r.ImportedAtUtc)
                        .FirstOrDefault();
                    var newerActiveExists = latestActive is not null &&
                                            (latestActive.ImportIndex > run.ImportIndex ||
                                             (latestActive.ImportIndex == run.ImportIndex &&
                                              latestActive.ImportedAtUtc > run.ImportedAtUtc));
                    if (!newerActiveExists)
                    {
                        var previous = ImportTracking.DeserializeManifest(run.PreviousManifestJson);
                        source.LastManifestJson = string.IsNullOrWhiteSpace(run.PreviousManifestJson) ? "{}" : run.PreviousManifestJson;
                        source.BookmarkCount = previous.Bookmarks.Count;
                        source.FolderCount = previous.Folders.Count;
                        source.ImportCount = Math.Max(0, source.ImportCount - 1);
                        _fsql.Update<ImportSourceEntity>().SetSource(source).ExecuteAffrows();
                        manifestRestored = true;
                    }
                }

                run.UndoneAtUtc = DateTime.UtcNow;
                _fsql.Update<ImportRunEntity>().SetSource(run).ExecuteAffrows();
            });

            return new UndoImportResult(linksRemoved, foldersRemoved, alreadyUndone, manifestRestored);
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Tag management: summaries, rename/merge, delete, orphan cleanup
    // ---------------------------------------------------------------------

    /// <summary>Lists every tag dictionary entry with how many active links use it and from which sources.</summary>
    public async Task<IReadOnlyList<TagSummary>> GetTagSummariesAsync(CancellationToken ct = default)
    {
        var tags = await _fsql.Select<TagEntity>().ToListAsync(ct).ConfigureAwait(false);
        var assignments = await _fsql.Select<LinkTagEntity>().ToListAsync(ct).ConfigureAwait(false);
        var activeLinkIds = (await _fsql.Select<LinkEntity>().ToListAsync(l => l.Id, ct).ConfigureAwait(false))
            .ToHashSet(StringComparer.Ordinal);
        var tagNames = tags.ToDictionary(t => t.Id, t => t.Name);

        return assignments
            .Where(a => activeLinkIds.Contains(a.LinkId) && tagNames.ContainsKey(a.TagId))
            .GroupBy(a => a.TagId)
            .Select(g => new
            {
                Name = tagNames[g.Key],
                Links = g.Select(a => a.LinkId).Distinct(StringComparer.Ordinal).Count(),
                Sources = g.Select(a => a.Source).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList(),
            })
            .Concat(tags
                .Where(t => assignments.All(a => a.TagId != t.Id))
                .Select(t => new { Name = t.Name, Links = 0, Sources = new List<string>() }))
            .OrderByDescending(x => x.Links)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new TagSummary(x.Name, x.Links, x.Sources))
            .ToList();
    }

    /// <summary>
    /// Renames a tag. When a tag with the new name already exists the two are merged: every link
    /// association (keeping its source) is moved to the existing tag and the old tag row is removed.
    /// </summary>
    public async Task<TagMergeResult> RenameTagAsync(string oldName, string newName, CancellationToken ct = default)
    {
        var normalizedNew = TagNormalizer.Normalize([newName ?? string.Empty], maxTags: 1).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(normalizedNew))
            throw new ArgumentException("A tag name is required.", nameof(newName));
        var oldNorm = (oldName ?? string.Empty).Trim().ToLowerInvariant();
        var newNorm = normalizedNew.ToLowerInvariant();

        return await RunWriteAsync(() =>
        {
            TagMergeResult? result = null;
            _fsql.Ado.Transaction(() =>
            {
                var tags = _fsql.Select<TagEntity>().ToList();
                var source = tags.FirstOrDefault(t => string.Equals(t.NormalizedName, oldNorm, StringComparison.Ordinal))
                    ?? throw new InvalidOperationException("TAG_NOT_FOUND");
                var target = tags.FirstOrDefault(t =>
                    t.Id != source.Id && string.Equals(t.NormalizedName, newNorm, StringComparison.Ordinal));

                var sourceAssignments = _fsql.Select<LinkTagEntity>().Where(lt => lt.TagId == source.Id).ToList();
                var affectedLinks = sourceAssignments.Select(a => a.LinkId).Distinct(StringComparer.Ordinal).Count();

                if (target is null)
                {
                    source.Name = normalizedNew;
                    source.NormalizedName = newNorm;
                    _fsql.Update<TagEntity>().SetSource(source).ExecuteAffrows();
                    result = new TagMergeResult(source.Name, normalizedNew, affectedLinks, Merged: false);
                    return;
                }

                var existing = _fsql.Select<LinkTagEntity>()
                    .Where(lt => lt.TagId == target.Id)
                    .ToList()
                    .Select(lt => (lt.LinkId, lt.Source))
                    .ToHashSet();
                foreach (var assignment in sourceAssignments)
                {
                    if (existing.Add((assignment.LinkId, assignment.Source)))
                    {
                        _fsql.Update<LinkTagEntity>()
                            .Set(lt => lt.TagId, target.Id)
                            .Where(lt => lt.LinkId == assignment.LinkId && lt.TagId == source.Id && lt.Source == assignment.Source)
                            .ExecuteAffrows();
                    }
                    else
                    {
                        _fsql.Delete<LinkTagEntity>()
                            .Where(lt => lt.LinkId == assignment.LinkId && lt.TagId == source.Id && lt.Source == assignment.Source)
                            .ExecuteAffrows();
                    }
                }

                _fsql.Delete<TagEntity>().Where(t => t.Id == source.Id).ExecuteAffrows();
                result = new TagMergeResult(source.Name, target.Name, affectedLinks, Merged: true);
            });
            return result!;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Deletes a tag and removes it from every link (including links currently in the trash).</summary>
    public async Task<bool> DeleteTagAsync(string name, CancellationToken ct = default)
    {
        var normalized = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0)
            return false;

        return await RunWriteAsync(() =>
        {
            var deleted = false;
            _fsql.Ado.Transaction(() =>
            {
                var tag = _fsql.Select<TagEntity>().Where(t => t.NormalizedName == normalized).First();
                if (tag is null)
                    return;
                _fsql.Delete<LinkTagEntity>().Where(lt => lt.TagId == tag.Id).ExecuteAffrows();
                _fsql.Delete<TagEntity>().Where(t => t.Id == tag.Id).ExecuteAffrows();
                deleted = true;
            });
            return deleted;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Deletes tag dictionary rows that no link (active or in trash) references.</summary>
    public async Task<int> DeleteOrphanTagsAsync(CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            var used = _fsql.Select<LinkTagEntity>().ToList(lt => lt.TagId).Distinct().ToList();
            if (used.Count == 0)
                return _fsql.Delete<TagEntity>().Where(t => t.Id > 0).ExecuteAffrows();
            return _fsql.Delete<TagEntity>().Where(t => !used.Contains(t.Id)).ExecuteAffrows();
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Library overview statistics
    // ---------------------------------------------------------------------

    public async Task<LibraryStats> GetLibraryStatsAsync(int topCount = 8, CancellationToken ct = default)
    {
        var links = await GetLinksAsync(ct).ConfigureAwait(false);
        var folders = await GetFoldersAsync(ct).ConfigureAwait(false);
        var deletedLinks = await GetDeletedLinksAsync(ct).ConfigureAwait(false);
        var deletedFolders = await GetDeletedFoldersAsync(ct).ConfigureAwait(false);

        topCount = Math.Max(1, topCount);
        var active = links.Where(l => !l.IsArchived).ToList();
        var archived = links.Count(l => l.IsArchived);

        List<CountedName> Top(IEnumerable<string> values) => values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .GroupBy(v => v.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new CountedName(g.First(), g.Count()))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(topCount)
            .ToList();

        var categories = Top(active.Select(l => l.Category));
        var domains = Top(active.Select(l => l.Domain));
        var tagValues = active.SelectMany(l => l.Tags).ToList();
        var topTags = Top(tagValues);
        var categoryCount = active
            .Select(l => (l.Category ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var tagCount = tagValues
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        return new LibraryStats(
            TotalLinks: active.Count,
            ArchivedLinks: archived,
            FavoriteLinks: active.Count(l => l.IsFavorite),
            AnalyzedLinks: active.Count(l => l.AnalysisStatus == AnalysisStatus.Done),
            PendingLinks: active.Count(l => l.AnalysisStatus == AnalysisStatus.New),
            FailedLinks: active.Count(l => l.AnalysisStatus == AnalysisStatus.Failed),
            GitHubLinks: active.Count(l => l.IsGitHub),
            BrokenLinks: active.Count(l => l.LinkHealth == LinkHealthStatus.Broken),
            TrashLinks: deletedLinks.Count,
            TrashFolders: deletedFolders.Count,
            FolderCount: folders.Count,
            CategoryCount: categoryCount,
            TagCount: tagCount,
            TopCategories: categories,
            TopDomains: domains,
            TopTags: topTags);
    }

    // ---------------------------------------------------------------------
    // Tracked import sources and run history
    // ---------------------------------------------------------------------

    public async Task<IReadOnlyList<ImportSourceRecord>> GetImportSourcesAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<ImportSourceEntity>()
            .OrderByDescending(s => s.LastImportedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(e => new ImportSourceRecord
        {
            Id = e.Id,
            Name = e.Name,
            Browser = e.Browser,
            SourceFile = e.SourceFile,
            CreatedAtUtc = FromDbDate(e.CreatedAtUtc),
            LastImportedAtUtc = FromDbDate(e.LastImportedAtUtc),
            ImportCount = e.ImportCount,
            BookmarkCount = e.BookmarkCount,
            FolderCount = e.FolderCount,
        }).ToList();
    }

    public async Task<IReadOnlyList<ImportRunRecord>> GetImportRunsAsync(
        string? sourceId = null,
        int limit = 100,
        CancellationToken ct = default)
    {
        var query = _fsql.Select<ImportRunEntity>();
        if (!string.IsNullOrEmpty(sourceId))
            query = query.Where(r => r.SourceId == sourceId);
        var runs = await query
            .OrderByDescending(r => r.ImportedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var sources = await _fsql.Select<ImportSourceEntity>().ToListAsync(ct).ConfigureAwait(false);
        var names = sources.ToDictionary(s => s.Id, s => s.Name, StringComparer.Ordinal);

        return runs
            .Take(Math.Max(1, limit))
            .Select(r => new ImportRunRecord
            {
                Id = r.Id,
                SourceId = r.SourceId,
                SourceName = names.TryGetValue(r.SourceId, out var name) ? name : string.Empty,
                SourceFile = r.SourceFile,
                Browser = r.Browser,
                ImportedAtUtc = FromDbDate(r.ImportedAtUtc),
                Total = r.Total,
                Added = r.Added,
                Skipped = r.Skipped,
                FoldersAdded = r.FoldersAdded,
                IsRecognizedSource = r.IsRecognizedSource,
                Diff = ImportTracking.DeserializeDiff(r.DiffJson),
                UndoneAtUtc = r.UndoneAtUtc is null ? null : FromDbDate(r.UndoneAtUtc.Value),
            })
            .ToList();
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

    private int NextLinkSortOrder()
    {
        // Include trashed rows so import order keeps growing monotonically even after deletions.
        var max = _fsql.Select<LinkEntity>().DisableGlobalFilter(SoftDeleteFilter).Max(l => l.SortOrder);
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

        /// <summary>Ids of folders created through this state (used to undo imports).</summary>
        public List<string> CreatedFolderIds { get; } = [];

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
                        ActivePathKey = key,
                        Depth = segments.Count - 1,
                        SortOrder = order,
                        CreatedAtUtc = nowUtc,
                        ImportedAtUtc = nowUtc,
                    };
                    _fsql.Insert(entity).ExecuteAffrows();
                    _byKey[key] = entity;
                    _nextOrder[parentId] = order + 1;
                    CreatedFolderIds.Add(entity.Id);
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
                        ActivePathKey = key,
                        Depth = prefix.Count - 1,
                        SortOrder = order,
                        CreatedAtUtc = nowUtc,
                        ImportedAtUtc = nowUtc,
                    };
                    _fsql.Insert(entity).ExecuteAffrows();
                    _byKey[key] = entity;
                    _nextOrder[parentId] = order + 1;
                    _nextOrder[entity.Id] = 0;
                    CreatedFolderIds.Add(entity.Id);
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
            // Each logical write operation is one soft-delete batch: all rows deleted by it share
            // a batch id/timestamp so a folder restore can bring back exactly that batch.
            using var batch = _softDelete.BeginBatch();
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
            using var batch = _softDelete.BeginBatch();
            return await Task.Run(action, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static LinkEntity ToEntity(LinkRecord link)
    {
        var normalized = string.IsNullOrWhiteSpace(link.NormalizedUrl)
            ? UrlNormalizer.TryNormalize(link.Url, out var parsed, out _) ? parsed : link.Url
            : link.NormalizedUrl;
        return new LinkEntity
        {
            Id = link.Id,
            Url = link.Url,
            NormalizedUrl = normalized,
            ActiveUrlKey = link.IsDeleted ? null : normalized,
            Title = link.Title,
            TitleCustomized = link.TitleCustomized,
            Description = link.Description,
            Summary = link.Summary,
            Category = link.Category,
            FolderId = string.IsNullOrEmpty(link.FolderId) ? null : link.FolderId,
            FolderPath = link.FolderPath,
            ReferenceCount = link.ReferenceCount,
            HasBaseReference = link.HasBaseReference,
            SortOrder = link.SortOrder,
            ManualOrder = link.ManualOrder,
            SourceBrowser = link.SourceBrowser,
            SourceFile = link.SourceFile,
            ImportRunId = string.IsNullOrEmpty(link.ImportRunId) ? null : link.ImportRunId,
            Domain = string.IsNullOrWhiteSpace(link.Domain) ? UrlNormalizer.GetDomain(link.Url) : link.Domain,
            IsFavorite = link.IsFavorite,
            IsArchived = link.IsArchived,
            ArchivedAtUtc = link.ArchivedAtUtc is null ? null : ToDbDate(link.ArchivedAtUtc.Value),
            LinkHealthStatus = (int)link.LinkHealth,
            LinkHealthHttpStatus = link.LinkHealthHttpStatus,
            LinkHealthError = string.IsNullOrEmpty(link.LinkHealthError) ? null : link.LinkHealthError,
            LinkHealthCheckedAtUtc = link.LinkHealthCheckedAtUtc is null ? null : ToDbDate(link.LinkHealthCheckedAtUtc.Value),
            IsDeleted = link.IsDeleted,
            DeletedAtUtc = link.DeletedAtUtc is null ? null : ToDbDate(link.DeletedAtUtc.Value),
            DeletedBatchId = string.IsNullOrEmpty(link.DeletedBatchId) ? null : link.DeletedBatchId,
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
            GitHubLanguagesJson = JsonSerializer.Serialize(link.GitHubLanguages),
            GitHubTopicsJson = JsonSerializer.Serialize(link.GitHubTopics),
            GitHubLicense = link.GitHubLicense,
            GitHubHomepage = link.GitHubHomepage,
            GitHubDefaultBranch = link.GitHubDefaultBranch,
            GitHubHtmlUrl = link.GitHubHtmlUrl,
            GitHubArchived = link.GitHubArchived,
            GitHubSyncedAtUtc = link.GitHubSyncedAtUtc is null ? null : ToDbDate(link.GitHubSyncedAtUtc.Value),
            GitHubLatestReleaseTag = string.IsNullOrEmpty(link.GitHubLatestReleaseTag) ? null : link.GitHubLatestReleaseTag,
            GitHubLatestReleaseAtUtc = link.GitHubLatestReleaseAtUtc is null ? null : ToDbDate(link.GitHubLatestReleaseAtUtc.Value),
            GitHubLatestTag = string.IsNullOrEmpty(link.GitHubLatestTag) ? null : link.GitHubLatestTag,
            GitHubLatestTagAtUtc = link.GitHubLatestTagAtUtc is null ? null : ToDbDate(link.GitHubLatestTagAtUtc.Value),
            GitHubLatestCommitAtUtc = link.GitHubLatestCommitAtUtc is null ? null : ToDbDate(link.GitHubLatestCommitAtUtc.Value),
            GitHubLatestCommitSha = string.IsNullOrEmpty(link.GitHubLatestCommitSha) ? null : link.GitHubLatestCommitSha,
            GitHubDmca = link.GitHubDmca,
        };
    }

    private static LinkRecord ToRecord(
        LinkEntity entity,
        List<string> tags,
        VirtualFolderSnapshot? virtualSnapshot = null)
    {
        var record = new LinkRecord
        {
        Id = entity.Id,
        Url = entity.Url,
        NormalizedUrl = entity.NormalizedUrl,
        Title = entity.Title,
        TitleCustomized = entity.TitleCustomized ?? false,
        Description = entity.Description,
        Summary = entity.Summary,
        Category = entity.Category,
        FolderId = entity.FolderId ?? string.Empty,
        FolderPath = entity.FolderPath,
        ReferenceCount = entity.ReferenceCount ?? ((entity.HasBaseReference ?? true) ? 1 : 0),
        HasBaseReference = entity.HasBaseReference ?? true,
        SortOrder = entity.SortOrder ?? 0,
        ManualOrder = entity.ManualOrder,
        SourceBrowser = entity.SourceBrowser,
        SourceFile = entity.SourceFile,
        ImportRunId = entity.ImportRunId ?? string.Empty,
        Domain = entity.Domain,
        IsFavorite = entity.IsFavorite,
        IsArchived = entity.IsArchived,
        ArchivedAtUtc = entity.ArchivedAtUtc is null ? null : FromDbDate(entity.ArchivedAtUtc.Value),
        LinkHealth = (LinkHealthStatus)entity.LinkHealthStatus,
        LinkHealthHttpStatus = entity.LinkHealthHttpStatus,
        LinkHealthError = entity.LinkHealthError ?? string.Empty,
        LinkHealthCheckedAtUtc = entity.LinkHealthCheckedAtUtc is null ? null : FromDbDate(entity.LinkHealthCheckedAtUtc.Value),
        IsDeleted = entity.IsDeleted,
        DeletedAtUtc = entity.DeletedAtUtc is null ? null : FromDbDate(entity.DeletedAtUtc.Value),
        DeletedBatchId = entity.DeletedBatchId ?? string.Empty,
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
        GitHubLanguages = DeserializeLanguages(entity.GitHubLanguagesJson),
        GitHubTopics = DeserializeTopics(entity.GitHubTopicsJson),
        GitHubLicense = entity.GitHubLicense,
        GitHubHomepage = entity.GitHubHomepage,
        GitHubDefaultBranch = entity.GitHubDefaultBranch,
        GitHubHtmlUrl = entity.GitHubHtmlUrl,
        GitHubArchived = entity.GitHubArchived,
        GitHubSyncedAtUtc = entity.GitHubSyncedAtUtc is null ? null : FromDbDate(entity.GitHubSyncedAtUtc.Value),
        GitHubLatestReleaseTag = entity.GitHubLatestReleaseTag ?? string.Empty,
        GitHubLatestReleaseAtUtc = entity.GitHubLatestReleaseAtUtc is null ? null : FromDbDate(entity.GitHubLatestReleaseAtUtc.Value),
        GitHubLatestTag = entity.GitHubLatestTag ?? string.Empty,
        GitHubLatestTagAtUtc = entity.GitHubLatestTagAtUtc is null ? null : FromDbDate(entity.GitHubLatestTagAtUtc.Value),
        GitHubLatestCommitAtUtc = entity.GitHubLatestCommitAtUtc is null ? null : FromDbDate(entity.GitHubLatestCommitAtUtc.Value),
        GitHubLatestCommitSha = entity.GitHubLatestCommitSha ?? string.Empty,
        GitHubDmca = entity.GitHubDmca ?? false,
        Tags = [.. tags],
        };
        if (virtualSnapshot is not null)
            ApplyVirtualFolderInfo(record, entity, virtualSnapshot);
        return record;
    }

    private static List<GitHubLanguageShare> DeserializeLanguages(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return (JsonSerializer.Deserialize<List<GitHubLanguageShare>>(json) ?? [])
                .Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Bytes > 0)
                .OrderByDescending(l => l.Bytes)
                .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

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
