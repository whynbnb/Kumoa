using FreeSql;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Storage;

/// <summary>
/// Hierarchical virtual folders and their reference-counted link memberships. Virtual folders are
/// independent from normal folders and tags, can be shared with normal folders, and keep their own
/// reference (at least 1) per link so deleting a normal folder only releases that folder's share.
/// </summary>
public sealed partial class LinkRepository
{
    private const string VirtualConversionBatchId = "virtual-conversion";

    public async Task<IReadOnlyList<VirtualFolderRecord>> GetVirtualFoldersAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<VirtualFolderEntity>()
            .OrderBy(f => f.ParentId)
            .OrderBy(f => f.SortOrder)
            .OrderBy(f => f.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return entities.Select(ToVirtualFolderRecord).ToList();
    }

    /// <summary>Lists soft-deleted virtual folders (used by trash/statistics and purge).</summary>
    public async Task<IReadOnlyList<VirtualFolderRecord>> GetDeletedVirtualFoldersAsync(CancellationToken ct = default)
    {
        var entities = await _fsql.Select<VirtualFolderEntity>()
            .DisableGlobalFilter(SoftDeleteFilter)
            .Where(f => f.IsDeleted)
            .OrderByDescending(f => f.DeletedAtUtc)
            .OrderBy(f => f.Path)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return entities.Select(ToVirtualFolderRecord).ToList();
    }

    public async Task<VirtualFolderRecord> AddVirtualFolderAsync(string? parentId, string name, CancellationToken ct = default)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("A virtual folder name is required.", nameof(name));

        return await RunWriteAsync(() =>
        {
            VirtualFolderRecord? result = null;
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<VirtualFolderEntity>().ToList();
                var byId = entities.ToDictionary(f => f.Id, StringComparer.Ordinal);
                VirtualFolderEntity? parent = null;
                if (!string.IsNullOrEmpty(parentId))
                {
                    if (!byId.TryGetValue(parentId, out parent))
                        throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");
                }

                var parentSegments = parent is null ? [] : BuildVirtualFolderSegments(parent, byId);
                var segments = new List<string>(parentSegments) { trimmed };
                var key = FolderPaths.ToKey(segments);
                if (entities.Any(f => string.Equals(f.PathKey, key, StringComparison.Ordinal)))
                    throw new InvalidOperationException("DUPLICATE_VIRTUAL_FOLDER");

                var parentKey = parent?.Id ?? string.Empty;
                var siblings = entities.Where(f => string.Equals(f.ParentId, parentKey, StringComparison.Ordinal)).ToList();
                var order = siblings.Count == 0 ? 0 : siblings.Max(f => f.SortOrder) + 1;
                var now = DateTime.UtcNow;
                var entity = new VirtualFolderEntity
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
                    IncludeInTotalsAndAnalysis = parent?.IncludeInTotalsAndAnalysis ?? false,
                };
                _fsql.Insert(entity).ExecuteAffrows();
                result = ToVirtualFolderRecord(entity);
            });
            return result!;
        }, ct).ConfigureAwait(false);
    }

    public async Task RenameVirtualFolderAsync(string folderId, string newName, CancellationToken ct = default)
    {
        var trimmed = (newName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("A virtual folder name is required.", nameof(newName));

        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<VirtualFolderEntity>().ToList();
                var target = entities.FirstOrDefault(f => f.Id == folderId)
                    ?? throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");
                if (string.Equals(target.Name, trimmed, StringComparison.Ordinal))
                    return;

                var original = SnapshotVirtualFolderValues(entities);
                target.Name = trimmed;
                RecalculateVirtualFolderPaths(entities);
                ApplyVirtualFolderTreeChanges(entities, original);
            });
        }, ct).ConfigureAwait(false);
    }

    public async Task MoveVirtualFolderAsync(string folderId, string? newParentId, CancellationToken ct = default)
    {
        var destinationId = newParentId ?? string.Empty;
        await RunWriteAsync(() =>
        {
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<VirtualFolderEntity>().ToList();
                var target = entities.FirstOrDefault(f => f.Id == folderId)
                    ?? throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");
                if (destinationId.Length > 0 &&
                    entities.All(f => !string.Equals(f.Id, destinationId, StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");
                }

                var descendants = GetDescendantIds(entities.Select(f => (f.Id, f.ParentId)), folderId);
                if (destinationId.Length > 0 &&
                    (string.Equals(destinationId, folderId, StringComparison.Ordinal) ||
                     descendants.Contains(destinationId)))
                {
                    throw new InvalidOperationException("CANNOT_MOVE_INTO_SELF");
                }

                if (string.Equals(target.ParentId, destinationId, StringComparison.Ordinal))
                    return;

                var original = SnapshotVirtualFolderValues(entities);
                var siblings = entities
                    .Where(f => f.Id != folderId && string.Equals(f.ParentId, destinationId, StringComparison.Ordinal))
                    .ToList();
                target.ParentId = destinationId;
                target.SortOrder = siblings.Count == 0 ? 0 : siblings.Max(f => f.SortOrder) + 1;
                RecalculateVirtualFolderPaths(entities);
                ApplyVirtualFolderTreeChanges(entities, original);
            });
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Enables or disables whether virtual-only links in the folder subtree count toward library
    /// totals and the default AI analysis scope. The flag follows the subtree so a root toggle
    /// includes every issue/child folder and individual children can still be overridden later.
    /// </summary>
    public async Task<int> SetVirtualFolderIncludeInTotalsAsync(
        string folderId,
        bool include,
        CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            var updated = 0;
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<VirtualFolderEntity>().ToList();
                if (entities.All(f => f.Id != folderId))
                    throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");
                var ids = GetDescendantIds(entities.Select(f => (f.Id, f.ParentId)), folderId);
                ids.Add(folderId);
                foreach (var folder in entities.Where(f => ids.Contains(f.Id)))
                {
                    if ((folder.IncludeInTotalsAndAnalysis ?? false) == include)
                        continue;
                    folder.IncludeInTotalsAndAnalysis = include;
                    _fsql.Update<VirtualFolderEntity>()
                        .Set(f => f.IncludeInTotalsAndAnalysis, include)
                        .Where(f => f.Id == folder.Id)
                        .ExecuteAffrows();
                    updated++;
                }
            });
            return updated;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a virtual folder subtree and releases its memberships. Links that are also held by a
    /// normal folder or by another virtual folder stay active; only links whose last reference was
    /// released are moved to the trash.
    /// </summary>
    public async Task<VirtualFolderDeleteResult> DeleteVirtualFolderAsync(string folderId, CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            var foldersDeleted = 0;
            var membershipsRemoved = 0;
            var linksDeleted = 0;
            _fsql.Ado.Transaction(() =>
            {
                var entities = _fsql.Select<VirtualFolderEntity>().ToList();
                if (entities.All(f => f.Id != folderId))
                    throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");

                var folderIds = GetDescendantIds(entities.Select(f => (f.Id, f.ParentId)), folderId);
                folderIds.Add(folderId);
                var memberships = _fsql.Select<VirtualFolderLinkEntity>()
                    .ToList()
                    .Where(m => folderIds.Contains(m.VirtualFolderId))
                    .ToList();
                var activeLinks = _fsql.Select<LinkEntity>().ToList().ToDictionary(l => l.Id, StringComparer.Ordinal);
                var perLink = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var membership in memberships)
                {
                    perLink[membership.LinkId] = perLink.GetValueOrDefault(membership.LinkId) + 1;
                }

                if (memberships.Count > 0)
                {
                    var ids = memberships.Select(m => (m.VirtualFolderId, m.LinkId)).ToList();
                    foreach (var group in ids.GroupBy(x => x.VirtualFolderId))
                    {
                        var folder = group.Key;
                        var linkIds = group.Select(x => x.LinkId).Distinct(StringComparer.Ordinal).ToList();
                        _fsql.Delete<VirtualFolderLinkEntity>()
                            .Where(m => m.VirtualFolderId == folder && linkIds.Contains(m.LinkId))
                            .ExecuteAffrows();
                    }
                    membershipsRemoved = memberships.Count;
                }

                foreach (var (linkId, count) in perLink)
                {
                    if (!activeLinks.TryGetValue(linkId, out var link))
                        continue;
                    var next = ReleaseReferencesCore(link, count);
                    if (next <= 0)
                    {
                        link.ReferenceCount = 0;
                        _fsql.Update<LinkEntity>()
                            .Set(l => l.ReferenceCount, 0)
                            .Set(l => l.HasBaseReference, false)
                            .Where(l => l.Id == link.Id)
                            .ExecuteAffrows();
                        _fsql.Delete<LinkEntity>().Where(l => l.Id == link.Id).ExecuteAffrows();
                        linksDeleted++;
                    }
                    else
                    {
                        _fsql.Update<LinkEntity>()
                            .Set(l => l.ReferenceCount, next)
                            .Where(l => l.Id == link.Id)
                            .ExecuteAffrows();
                        link.ReferenceCount = next;
                    }
                }

                _fsql.Delete<VirtualFolderEntity>().Where(f => folderIds.Contains(f.Id)).ExecuteAffrows();
                foldersDeleted = folderIds.Count;
            });
            return new VirtualFolderDeleteResult(foldersDeleted, membershipsRemoved, linksDeleted);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Adds reference-counted virtual folder memberships for the selected active links.</summary>
    public async Task<int> AddLinksToVirtualFolderAsync(
        string virtualFolderId,
        IEnumerable<string> linkIds,
        CancellationToken ct = default)
    {
        var idList = linkIds.Distinct(StringComparer.Ordinal).ToList();
        if (string.IsNullOrWhiteSpace(virtualFolderId) || idList.Count == 0)
            return 0;

        return await RunWriteAsync(() =>
        {
            var added = 0;
            _fsql.Ado.Transaction(() =>
            {
                var folder = _fsql.Select<VirtualFolderEntity>().Where(f => f.Id == virtualFolderId).First()
                    ?? throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");
                var links = _fsql.Select<LinkEntity>()
                    .Where(l => idList.Contains(l.Id))
                    .ToList();
                var now = DateTime.UtcNow;
                foreach (var link in links)
                {
                    if (AddVirtualMembershipCore(_fsql, folder, link, now))
                        added++;
                }
            });
            return added;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes links from a virtual folder (including child virtual folders). Links referenced by a
    /// normal folder or another virtual folder remain active; links whose reference count reaches
    /// zero are moved to the trash.
    /// </summary>
    public async Task<VirtualFolderDeleteResult> RemoveLinksFromVirtualFolderAsync(
        string virtualFolderId,
        IEnumerable<string> linkIds,
        CancellationToken ct = default)
    {
        var idList = linkIds.Distinct(StringComparer.Ordinal).ToList();
        if (string.IsNullOrWhiteSpace(virtualFolderId) || idList.Count == 0)
            return new VirtualFolderDeleteResult(0, 0, 0);

        return await RunWriteAsync(() =>
        {
            var membershipsRemoved = 0;
            var linksDeleted = 0;
            _fsql.Ado.Transaction(() =>
            {
                var folders = _fsql.Select<VirtualFolderEntity>().ToList();
                if (folders.All(f => f.Id != virtualFolderId))
                    throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");

                var folderIds = GetDescendantIds(folders.Select(f => (f.Id, f.ParentId)), virtualFolderId);
                folderIds.Add(virtualFolderId);
                var memberships = _fsql.Select<VirtualFolderLinkEntity>()
                    .Where(m => folderIds.Contains(m.VirtualFolderId) && idList.Contains(m.LinkId))
                    .ToList();
                var links = _fsql.Select<LinkEntity>()
                    .Where(l => idList.Contains(l.Id))
                    .ToList()
                    .ToDictionary(l => l.Id, StringComparer.Ordinal);

                foreach (var membership in memberships)
                {
                    _fsql.Delete<VirtualFolderLinkEntity>()
                        .Where(m => m.VirtualFolderId == membership.VirtualFolderId && m.LinkId == membership.LinkId)
                        .ExecuteAffrows();
                    membershipsRemoved++;
                }

                foreach (var group in memberships.GroupBy(m => m.LinkId, StringComparer.Ordinal))
                {
                    if (!links.TryGetValue(group.Key, out var link))
                        continue;
                    var next = ReleaseReferencesCore(link, group.Count());
                    if (next <= 0)
                    {
                        _fsql.Update<LinkEntity>()
                            .Set(l => l.ReferenceCount, 0)
                            .Where(l => l.Id == link.Id)
                            .ExecuteAffrows();
                        _fsql.Delete<LinkEntity>().Where(l => l.Id == link.Id).ExecuteAffrows();
                        linksDeleted++;
                    }
                    else
                    {
                        _fsql.Update<LinkEntity>()
                            .Set(l => l.ReferenceCount, next)
                            .Where(l => l.Id == link.Id)
                            .ExecuteAffrows();
                    }
                }
            });
            return new VirtualFolderDeleteResult(0, membershipsRemoved, linksDeleted);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes selected links from a normal folder subtree without touching their virtual folder
    /// references. Links that still have virtual references stay active (unfiled); the rest move
    /// to the trash as usual.
    /// </summary>
    public async Task<LinkDetachResult> DeleteLinksFromFolderAsync(
        string folderId,
        IEnumerable<string> linkIds,
        CancellationToken ct = default)
    {
        var idList = linkIds.Distinct(StringComparer.Ordinal).ToList();
        if (idList.Count == 0)
            return new LinkDetachResult(0, 0);

        return await RunWriteAsync(() =>
        {
            var detached = 0;
            var trashed = 0;
            _fsql.Ado.Transaction(() =>
            {
                var folders = _fsql.Select<FolderEntity>().ToList();
                if (folders.All(f => f.Id != folderId))
                    throw new InvalidOperationException("FOLDER_NOT_FOUND");
                var folderIds = GetDescendantIds(folders.Select(f => (f.Id, f.ParentId)), folderId);
                folderIds.Add(folderId);
                var links = _fsql.Select<LinkEntity>()
                    .Where(l => idList.Contains(l.Id))
                    .ToList();
                foreach (var link in links)
                {
                    if (string.IsNullOrEmpty(link.FolderId) || !folderIds.Contains(link.FolderId))
                        continue;
                    detached++;
                    if (link.HasBaseReference != false)
                    {
                        var next = ReleaseReferencesCore(link, 1);
                        link.HasBaseReference = false;
                        if (next <= 0)
                        {
                            _fsql.Update<LinkEntity>()
                                .Set(l => l.ReferenceCount, 0)
                                .Set(l => l.HasBaseReference, false)
                                .Where(l => l.Id == link.Id)
                                .ExecuteAffrows();
                            _fsql.Delete<LinkEntity>().Where(l => l.Id == link.Id).ExecuteAffrows();
                            trashed++;
                            continue;
                        }

                        link.ReferenceCount = next;
                    }

                    _fsql.Update<LinkEntity>()
                        .Set(l => l.FolderId, (string?)null)
                        .Set(l => l.FolderPath, string.Empty)
                        .Set(l => l.ReferenceCount, link.ReferenceCount)
                        .Set(l => l.HasBaseReference, false)
                        .Where(l => l.Id == link.Id)
                        .ExecuteAffrows();
                }
            });
            return new LinkDetachResult(detached, trashed);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Converts a normal folder subtree into virtual folders while preserving its hierarchy. Links
    /// inside are moved to reference-counted memberships; the original normal folder rows are kept
    /// out of the trash and cleaned up on compaction.
    /// </summary>
    public async Task<VirtualFolderConversionResult> ConvertFolderToVirtualFolderAsync(
        string folderId,
        CancellationToken ct = default)
    {
        return await RunWriteAsync(() =>
        {
            string rootVirtualId = string.Empty;
            var foldersConverted = 0;
            var linksConverted = 0;
            var foldersCreated = 0;
            _fsql.Ado.Transaction(() =>
            {
                var folders = _fsql.Select<FolderEntity>().ToList();
                var target = folders.FirstOrDefault(f => f.Id == folderId)
                    ?? throw new InvalidOperationException("FOLDER_NOT_FOUND");
                var byId = folders.ToDictionary(f => f.Id, StringComparer.Ordinal);
                var subtree = GetDescendantIds(folders.Select(f => (f.Id, f.ParentId)), folderId);
                subtree.Add(folderId);

                var now = DateTime.UtcNow;
                var virtualState = new VirtualFolderWriteState(_fsql);
                var map = new Dictionary<string, VirtualFolderEntity>(StringComparer.Ordinal);
                foreach (var folder in folders
                             .Where(f => subtree.Contains(f.Id))
                             .OrderBy(f => f.Depth)
                             .ThenBy(f => f.SortOrder))
                {
                    var segments = BuildFolderSegments(folder, byId);
                    var vf = virtualState.EnsureChain(segments, now);
                    if (vf is null)
                        continue;
                    map[folder.Id] = vf;
                    foldersConverted++;
                }

                // Converted normal folders previously counted in library totals/analysis; keep that
                // behavior by opting the converted virtual folders in by default.
                foreach (var vf in map.Values.DistinctBy(f => f.Id))
                {
                    if (vf.IncludeInTotalsAndAnalysis == true)
                        continue;
                    vf.IncludeInTotalsAndAnalysis = true;
                    _fsql.Update<VirtualFolderEntity>()
                        .Set(f => f.IncludeInTotalsAndAnalysis, true)
                        .Where(f => f.Id == vf.Id)
                        .ExecuteAffrows();
                }

                rootVirtualId = map.TryGetValue(folderId, out var root) ? root.Id : string.Empty;
                foldersCreated = virtualState.CreatedFolderIds.Count;

                var links = _fsql.Select<LinkEntity>()
                    .Where(l => l.FolderId != null && l.FolderId != string.Empty)
                    .ToList()
                    .Where(l => subtree.Contains(l.FolderId!))
                    .ToList();
                foreach (var link in links)
                {
                    if (!map.TryGetValue(link.FolderId!, out var vf))
                        continue;
                    var existing = _fsql.Select<VirtualFolderLinkEntity>()
                        .Where(m => m.VirtualFolderId == vf.Id && m.LinkId == link.Id)
                        .First();
                    if (existing is null)
                    {
                        // The normal folder reference is replaced by the virtual folder membership,
                        // so the total reference count stays unchanged.
                        _fsql.Insert(new VirtualFolderLinkEntity
                        {
                            VirtualFolderId = vf.Id,
                            LinkId = link.Id,
                            RefCount = 1,
                            AddedAtUtc = now,
                        }).ExecuteAffrows();
                    }
                    else
                    {
                        ReleaseReferencesCore(link, 1);
                    }
                    link.FolderId = null;
                    link.FolderPath = string.Empty;
                    link.HasBaseReference = false;
                    link.ReferenceCount = Math.Max(0, link.ReferenceCount ?? 0);
                    _fsql.Update<LinkEntity>()
                        .Set(l => l.FolderId, (string?)null)
                        .Set(l => l.FolderPath, string.Empty)
                        .Set(l => l.ReferenceCount, link.ReferenceCount)
                        .Set(l => l.HasBaseReference, false)
                        .Where(l => l.Id == link.Id)
                        .ExecuteAffrows();
                    linksConverted++;
                }

                // Soft delete the converted normal folder shell, tagging the batch as a conversion so
                // it does not appear as a deleted folder in the trash.
                _fsql.Delete<FolderEntity>().Where(f => subtree.Contains(f.Id)).ExecuteAffrows();
                _fsql.Update<FolderEntity>()
                    .DisableGlobalFilter(SoftDeleteFilter)
                    .Set(f => f.DeletedBatchId, VirtualConversionBatchId)
                    .Where(f => subtree.Contains(f.Id))
                    .ExecuteAffrows();
            });
            return new VirtualFolderConversionResult(rootVirtualId, foldersConverted, linksConverted)
            {
                FoldersCreated = foldersCreated,
            };
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Converts a tag into a root virtual folder containing the same active links and removes the
    /// tag. Links keep their normal library reference and gain a shared virtual folder reference.
    /// </summary>
    public async Task<VirtualFolderConversionResult> ConvertTagToVirtualFolderAsync(
        string tagName,
        CancellationToken ct = default)
    {
        var normalized = (tagName ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0)
            throw new ArgumentException("A tag name is required.", nameof(tagName));

        return await RunWriteAsync(() =>
        {
            string virtualFolderId = string.Empty;
            var foldersCreated = 0;
            var linksLinked = 0;
            _fsql.Ado.Transaction(() =>
            {
                var tag = _fsql.Select<TagEntity>().Where(t => t.NormalizedName == normalized).First()
                    ?? throw new InvalidOperationException("TAG_NOT_FOUND");
                var now = DateTime.UtcNow;
                var virtualState = new VirtualFolderWriteState(_fsql);
                var folder = virtualState.EnsureChain([tag.Name.Trim()], now)
                    ?? throw new InvalidOperationException("VIRTUAL_FOLDER_NOT_FOUND");
                virtualFolderId = folder.Id;
                foldersCreated = virtualState.CreatedFolderIds.Count;

                var assignments = _fsql.Select<LinkTagEntity>().Where(lt => lt.TagId == tag.Id).ToList();
                var linkIds = assignments.Select(a => a.LinkId).Distinct(StringComparer.Ordinal).ToList();
                var activeLinks = _fsql.Select<LinkEntity>()
                    .Where(l => linkIds.Contains(l.Id))
                    .ToList();
                foreach (var link in activeLinks)
                {
                    AddVirtualMembershipCore(_fsql, folder, link, now);
                    linksLinked++;
                }

                _fsql.Delete<LinkTagEntity>().Where(lt => lt.TagId == tag.Id).ExecuteAffrows();
                _fsql.Delete<TagEntity>().Where(t => t.Id == tag.Id).ExecuteAffrows();
            });
            return new VirtualFolderConversionResult(virtualFolderId, foldersCreated > 0 ? 1 : 0, linksLinked)
            {
                FoldersCreated = foldersCreated,
            };
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Virtual folder helpers
    // ---------------------------------------------------------------------

    private sealed record VirtualFolderSnapshot(
        IReadOnlyDictionary<string, List<(string FolderId, int RefCount)>> ByLink,
        IReadOnlyDictionary<string, VirtualFolderEntity> FoldersById)
    {
        public static readonly VirtualFolderSnapshot Empty = new(
            new Dictionary<string, List<(string FolderId, int RefCount)>>(StringComparer.Ordinal),
            new Dictionary<string, VirtualFolderEntity>(StringComparer.Ordinal));
    }

    private async Task<VirtualFolderSnapshot> LoadVirtualFolderSnapshotAsync(CancellationToken ct)
    {
        var folders = await _fsql.Select<VirtualFolderEntity>().ToListAsync(ct).ConfigureAwait(false);
        var memberships = await _fsql.Select<VirtualFolderLinkEntity>().ToListAsync(ct).ConfigureAwait(false);
        return BuildVirtualFolderSnapshot(folders, memberships);
    }

    private VirtualFolderSnapshot LoadVirtualFolderSnapshot()
    {
        var folders = _fsql.Select<VirtualFolderEntity>().ToList();
        var memberships = _fsql.Select<VirtualFolderLinkEntity>().ToList();
        return BuildVirtualFolderSnapshot(folders, memberships);
    }

    private static VirtualFolderSnapshot BuildVirtualFolderSnapshot(
        IReadOnlyList<VirtualFolderEntity> folders,
        IReadOnlyList<VirtualFolderLinkEntity> memberships)
    {
        var folderById = folders.ToDictionary(f => f.Id, StringComparer.Ordinal);
        var byLink = new Dictionary<string, List<(string FolderId, int RefCount)>>(StringComparer.Ordinal);
        foreach (var membership in memberships)
        {
            if (!folderById.ContainsKey(membership.VirtualFolderId))
                continue;
            if (!byLink.TryGetValue(membership.LinkId, out var list))
            {
                list = [];
                byLink[membership.LinkId] = list;
            }
            list.Add((membership.VirtualFolderId, Math.Max(1, membership.RefCount ?? 1)));
        }
        return new VirtualFolderSnapshot(byLink, folderById);
    }

    private static void ApplyVirtualFolderInfo(
        LinkRecord record,
        LinkEntity entity,
        VirtualFolderSnapshot snapshot)
    {
        var memberships = snapshot.ByLink.TryGetValue(entity.Id, out var list) ? list : [];
        record.VirtualFolderIds = memberships
            .Select(m => m.FolderId)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        record.VirtualFolderPaths = memberships
            .Select(m => snapshot.FoldersById.TryGetValue(m.FolderId, out var folder) ? folder.Path : null)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        record.HasBaseReference = entity.HasBaseReference ?? true;
        var fallback = (record.HasBaseReference ? 1 : 0) + memberships.Count;
        record.ReferenceCount = entity.ReferenceCount ?? fallback;
        if (!entity.IsDeleted && record.ReferenceCount <= 0)
            record.ReferenceCount = Math.Max(1, memberships.Count);
        record.ReferenceCount = Math.Max(0, record.ReferenceCount);
    }

    /// <summary>Adds one virtual folder membership and increments the link's total reference count.</summary>
    private static bool AddVirtualMembershipCore(IFreeSql fsql, VirtualFolderEntity folder, LinkEntity link, DateTime now)
    {
        var existing = fsql.Select<VirtualFolderLinkEntity>()
            .Where(m => m.VirtualFolderId == folder.Id && m.LinkId == link.Id)
            .First();
        if (existing is not null)
        {
            if ((existing.RefCount ?? 1) < 1)
            {
                existing.RefCount = 1;
                fsql.Update<VirtualFolderLinkEntity>()
                    .SetSource(existing)
                    .Where(m => m.VirtualFolderId == folder.Id && m.LinkId == link.Id)
                    .ExecuteAffrows();
            }
            return false;
        }

        fsql.Insert(new VirtualFolderLinkEntity
        {
            VirtualFolderId = folder.Id,
            LinkId = link.Id,
            RefCount = 1,
            AddedAtUtc = now,
        }).ExecuteAffrows();

        var current = link.ReferenceCount ?? ((link.HasBaseReference ?? true) ? 1 : 0);
        var next = Math.Max(0, current) + 1;
        link.ReferenceCount = next;
        link.HasBaseReference ??= true;
        fsql.Update<LinkEntity>()
            .Set(l => l.ReferenceCount, next)
            .Set(l => l.HasBaseReference, link.HasBaseReference)
            .Where(l => l.Id == link.Id)
            .ExecuteAffrows();
        return true;
    }

    private static int ReleaseReferencesCore(LinkEntity link, int count)
    {
        var current = link.ReferenceCount ?? ((link.HasBaseReference ?? true) ? 1 : 0);
        var next = Math.Max(0, current - Math.Max(0, count));
        link.ReferenceCount = next;
        return next;
    }

    private static VirtualFolderRecord ToVirtualFolderRecord(VirtualFolderEntity entity) => new()
    {
        Id = entity.Id,
        ParentId = entity.ParentId,
        Name = entity.Name,
        Path = entity.Path,
        Depth = entity.Depth,
        SortOrder = entity.SortOrder,
        ImportedAtUtc = FromDbDate(entity.ImportedAtUtc),
        IncludeInTotalsAndAnalysis = entity.IncludeInTotalsAndAnalysis ?? false,
        IsDeleted = entity.IsDeleted,
        DeletedAtUtc = entity.DeletedAtUtc is null ? null : FromDbDate(entity.DeletedAtUtc.Value),
        DeletedBatchId = entity.DeletedBatchId ?? string.Empty,
    };

    private static List<string> BuildVirtualFolderSegments(
        VirtualFolderEntity folder,
        IReadOnlyDictionary<string, VirtualFolderEntity> byId)
    {
        var segments = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        VirtualFolderEntity? current = folder;
        while (current is not null && visited.Add(current.Id))
        {
            segments.Insert(0, current.Name);
            current = !string.IsNullOrEmpty(current.ParentId) && byId.TryGetValue(current.ParentId, out var parent)
                ? parent
                : null;
        }
        return segments;
    }

    private static Dictionary<string, (string Name, string ParentId, string Path, string PathKey, int Depth, int SortOrder)>
        SnapshotVirtualFolderValues(IEnumerable<VirtualFolderEntity> entities)
        => entities.ToDictionary(
            f => f.Id,
            f => (f.Name, f.ParentId, f.Path, f.PathKey, f.Depth, f.SortOrder),
            StringComparer.Ordinal);

    private static void RecalculateVirtualFolderPaths(List<VirtualFolderEntity> entities)
    {
        var byId = entities.ToDictionary(f => f.Id, StringComparer.Ordinal);
        var cache = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);

        List<string> Visit(VirtualFolderEntity folder)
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
                throw new InvalidOperationException("DUPLICATE_VIRTUAL_FOLDER");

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

    private void ApplyVirtualFolderTreeChanges(
        IEnumerable<VirtualFolderEntity> entities,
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
            _fsql.Update<VirtualFolderEntity>().SetSource(folder).ExecuteAffrows();
        }
    }

    private static HashSet<string> GetDescendantIds(IEnumerable<(string Id, string ParentId)> nodes, string rootId)
    {
        var list = nodes.ToList();
        var children = list
            .GroupBy(n => n.ParentId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(n => n.Id).ToList(), StringComparer.Ordinal);
        var result = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(rootId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!result.Add(current))
                continue;
            if (children.TryGetValue(current, out var nested))
            {
                foreach (var child in nested)
                    pending.Push(child);
            }
        }
        result.Remove(rootId);
        return result;
    }

    /// <summary>
    /// Loads the virtual folder table once per transaction and creates/reuses chains by path key.
    /// </summary>
    private sealed class VirtualFolderWriteState
    {
        private readonly IFreeSql _fsql;
        private readonly Dictionary<string, VirtualFolderEntity> _byKey;
        private readonly Dictionary<string, int> _nextOrder;

        public List<string> CreatedFolderIds { get; } = [];

        public VirtualFolderWriteState(IFreeSql fsql)
        {
            _fsql = fsql;
            var existing = fsql.Select<VirtualFolderEntity>().ToList();
            _byKey = existing.ToDictionary(f => f.PathKey, StringComparer.Ordinal);
            _nextOrder = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var group in existing.GroupBy(f => f.ParentId, StringComparer.Ordinal))
                _nextOrder[group.Key] = group.Max(f => f.SortOrder) + 1;
        }

        public VirtualFolderEntity? EnsureChain(IReadOnlyList<string> segments, DateTime nowUtc)
        {
            if (segments.Count == 0)
                return null;

            var parentId = string.Empty;
            var prefix = new List<string>();
            VirtualFolderEntity? current = null;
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
                    entity = new VirtualFolderEntity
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
}
