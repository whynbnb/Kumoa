using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Storage;

/// <summary>Staging storage and merge operations for remote link-sync sources.</summary>
public sealed partial class LinkRepository
{
    // ---------------------------------------------------------------------
    // Sync sources
    // ---------------------------------------------------------------------

    public async Task<IReadOnlyList<SyncSourceRecord>> GetSyncSourcesAsync(CancellationToken ct = default)
    {
        var sources = await _fsql.Select<SyncSourceEntity>()
            .OrderByDescending(s => s.CreatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (sources.Count == 0)
            return [];

        var items = await _fsql.Select<SyncItemEntity>()
            .Where(i => i.IsInSource == true)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var activeIds = (await _fsql.Select<LinkEntity>()
                .ToListAsync(l => l.Id, ct)
                .ConfigureAwait(false))
            .ToHashSet(StringComparer.Ordinal);
        var itemsBySource = items
            .GroupBy(i => i.SourceId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        return sources.Select(source =>
        {
            var sourceItems = itemsBySource.TryGetValue(source.Id, out var list) ? list : [];
            var merged = sourceItems.Count(i =>
                !string.IsNullOrWhiteSpace(i.MergedLinkId) && activeIds.Contains(i.MergedLinkId));
            return ToSyncSourceRecord(source, sourceItems.Count, merged);
        }).ToList();
    }

    public async Task<SyncSourceRecord?> GetSyncSourceAsync(string id, CancellationToken ct = default)
    {
        var sources = await GetSyncSourcesAsync(ct).ConfigureAwait(false);
        return sources.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
    }

    public async Task<SyncSourceRecord> CreateSyncSourceAsync(SyncSourceRecord source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var kind = LinkSyncKinds.Normalize(source.Kind);
        var isWeekly = LinkSyncKinds.IsWeekly(kind);
        var owner = isWeekly ? string.Empty : GitHubOwnerNames.Normalize(source.Owner);
        var name = Truncate(source.Name?.Trim() ?? string.Empty, 256);
        if (name.Length == 0)
            name = DefaultSyncSourceName(kind);

        return await RunWriteAsync(() =>
        {
            var duplicate = _fsql.Select<SyncSourceEntity>().ToList().Any(s =>
                string.Equals(s.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals((s.Owner ?? string.Empty).Trim(), owner, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
                throw new InvalidOperationException("DUPLICATE_SYNC_SOURCE");

            var now = DateTime.UtcNow;
            var entity = new SyncSourceEntity
            {
                Id = string.IsNullOrWhiteSpace(source.Id) ? Guid.NewGuid().ToString("N") : source.Id,
                Name = name,
                Kind = kind,
                Owner = owner,
                TargetFolder = NormalizeFolder(source.TargetFolder),
                SyncMode = SyncModes.Normalize(source.SyncMode),
                IntervalHours = SyncModes.NormalizeIntervalHours(source.IntervalHours),
                IncludeForks = !isWeekly && source.IncludeForks,
                OnlyGitHubRepos = isWeekly && source.OnlyGitHubRepos,
                FolderLayout = WeeklyFolderLayouts.NormalizeForSource(kind, source.FolderLayout),
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            };
            _fsql.Insert(entity).ExecuteAffrows();
            return ToSyncSourceRecord(entity, 0, 0);
        }, ct).ConfigureAwait(false);
    }

    public async Task<bool> UpdateSyncSourceAsync(SyncSourceRecord source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(source.Id))
            return false;
        var kind = LinkSyncKinds.Normalize(source.Kind);
        var isWeekly = LinkSyncKinds.IsWeekly(kind);
        var owner = isWeekly ? string.Empty : GitHubOwnerNames.Normalize(source.Owner);
        var name = Truncate(source.Name?.Trim() ?? string.Empty, 256);

        return await RunWriteAsync(() =>
        {
            var entity = _fsql.Select<SyncSourceEntity>().Where(s => s.Id == source.Id).First();
            if (entity is null)
                return false;

            var duplicate = _fsql.Select<SyncSourceEntity>().ToList().Any(s =>
                !string.Equals(s.Id, entity.Id, StringComparison.Ordinal) &&
                string.Equals(s.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals((s.Owner ?? string.Empty).Trim(), owner, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
                throw new InvalidOperationException("DUPLICATE_SYNC_SOURCE");

            entity.Name = name.Length == 0 ? DefaultSyncSourceName(kind) : name;
            entity.Kind = kind;
            entity.Owner = owner;
            entity.TargetFolder = NormalizeFolder(source.TargetFolder);
            entity.SyncMode = SyncModes.Normalize(source.SyncMode);
            entity.IntervalHours = SyncModes.NormalizeIntervalHours(source.IntervalHours);
            entity.IncludeForks = !isWeekly && source.IncludeForks;
            entity.OnlyGitHubRepos = isWeekly && source.OnlyGitHubRepos;
            entity.FolderLayout = WeeklyFolderLayouts.NormalizeForSource(kind, source.FolderLayout);
            entity.UpdatedAtUtc = DateTime.UtcNow;
            _fsql.Update<SyncSourceEntity>().SetSource(entity).ExecuteAffrows();
            return true;
        }, ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteSyncSourceAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        return await RunWriteAsync(() =>
        {
            var exists = _fsql.Select<SyncSourceEntity>().Where(s => s.Id == id).Count() > 0;
            if (!exists)
                return false;

            _fsql.Ado.Transaction(() =>
            {
                // Soft deletes via the FreeSql AOP; merged library links are never touched.
                _fsql.Delete<SyncItemEntity>().Where(i => i.SourceId == id).ExecuteAffrows();
                _fsql.Delete<SyncSourceEntity>().Where(s => s.Id == id).ExecuteAffrows();
            });
            return true;
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Sync runs (staging)
    // ---------------------------------------------------------------------

    public async Task<SyncRunResult> ApplySyncSnapshotAsync(
        string sourceId,
        IReadOnlyList<SyncItemRecord> remoteItems,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(remoteItems);
        return await RunWriteAsync(() =>
        {
            var result = new SyncRunResult(sourceId, string.Empty, 0, 0, 0);
            _fsql.Ado.Transaction(() =>
            {
                var source = _fsql.Select<SyncSourceEntity>().Where(s => s.Id == sourceId).First();
                if (source is null)
                    throw new InvalidOperationException("SYNC_SOURCE_NOT_FOUND");

                var now = DateTime.UtcNow;
                var existingItems = _fsql.Select<SyncItemEntity>().Where(i => i.SourceId == sourceId).ToList();
                var byUrl = existingItems
                    .GroupBy(i => i.NormalizedUrl, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var newCount = 0;
                var removedCount = 0;
                var order = 0;

                foreach (var item in remoteItems)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(item.NormalizedUrl) || string.IsNullOrWhiteSpace(item.Url))
                        continue;
                    if (!seen.Add(item.NormalizedUrl))
                        continue;

                    if (byUrl.TryGetValue(item.NormalizedUrl, out var entity))
                    {
                        var wasPresent = entity.IsInSource ?? true;
                        ApplyItemToEntity(item, entity);
                        entity.IsInSource = true;
                        entity.SortOrder = order++;
                        entity.LastSeenAtUtc = now;
                        if (!wasPresent)
                            newCount++;
                        _fsql.Update<SyncItemEntity>().SetSource(entity).ExecuteAffrows();
                    }
                    else
                    {
                        entity = new SyncItemEntity
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            SourceId = sourceId,
                            FirstSeenAtUtc = now,
                        };
                        ApplyItemToEntity(item, entity);
                        entity.IsInSource = true;
                        entity.SortOrder = order++;
                        entity.LastSeenAtUtc = now;
                        _fsql.Insert(entity).ExecuteAffrows();
                        byUrl[item.NormalizedUrl] = entity;
                        newCount++;
                    }
                }

                foreach (var entity in existingItems)
                {
                    if (seen.Contains(entity.NormalizedUrl) || entity.IsInSource == false)
                        continue;
                    entity.IsInSource = false;
                    _fsql.Update<SyncItemEntity>()
                        .Set(i => i.IsInSource, false)
                        .Where(i => i.Id == entity.Id)
                        .ExecuteAffrows();
                    removedCount++;
                }

                source.LastAttemptAtUtc = now;
                source.LastSyncAtUtc = now;
                source.LastSyncError = string.Empty;
                source.LastSyncNewCount = newCount;
                source.LastSyncRemovedCount = removedCount;
                source.UpdatedAtUtc = now;
                _fsql.Update<SyncSourceEntity>().SetSource(source).ExecuteAffrows();
                result = new SyncRunResult(sourceId, source.Name, order, newCount, removedCount);
            });
            return result;
        }, ct).ConfigureAwait(false);
    }

    public async Task RecordSyncFailureAsync(string sourceId, string error, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return;
        await RunWriteAsync(() =>
        {
            var source = _fsql.Select<SyncSourceEntity>().Where(s => s.Id == sourceId).First();
            if (source is null)
                return;
            var now = DateTime.UtcNow;
            source.LastAttemptAtUtc = now;
            source.LastSyncError = Truncate(error ?? string.Empty, 1000);
            source.UpdatedAtUtc = now;
            _fsql.Update<SyncSourceEntity>().SetSource(source).ExecuteAffrows();
        }, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SyncItemRecord>> GetSyncItemsAsync(
        string sourceId,
        bool includeRemoved = false,
        CancellationToken ct = default)
    {
        var query = _fsql.Select<SyncItemEntity>().Where(i => i.SourceId == sourceId);
        if (!includeRemoved)
            query = query.Where(i => i.IsInSource == true);
        var entities = await query
            .OrderBy(i => i.SortOrder)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (entities.Count == 0)
            return [];

        var activeLinks = await _fsql.Select<LinkEntity>()
            .ToListAsync(l => new { l.Id, l.NormalizedUrl }, ct)
            .ConfigureAwait(false);
        var activeIds = activeLinks.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var activeByUrl = activeLinks
            .GroupBy(l => l.NormalizedUrl, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        return entities
            .Select(entity => ToSyncItemRecord(entity, activeIds, activeByUrl))
            .ToList();
    }

    // ---------------------------------------------------------------------
    // Merge staged links into the library
    // ---------------------------------------------------------------------

    public async Task<SyncMergeResult> MergeSyncItemsAsync(
        string sourceId,
        IReadOnlyCollection<string> itemIds,
        CancellationToken ct = default)
    {
        var ids = itemIds.Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            return new SyncMergeResult(0, 0, 0, []);

        return await RunWriteAsync(() =>
        {
            var addedIds = new List<string>();
            var added = 0;
            var existing = 0;
            var shared = 0;
            var skipped = 0;
            _fsql.Ado.Transaction(() =>
            {
                var source = _fsql.Select<SyncSourceEntity>().Where(s => s.Id == sourceId).First();
                if (source is null)
                    throw new InvalidOperationException("SYNC_SOURCE_NOT_FOUND");

                var items = _fsql.Select<SyncItemEntity>()
                    .Where(i => i.SourceId == sourceId && ids.Contains(i.Id))
                    .OrderBy(i => i.SortOrder)
                    .ToList();
                var activeLinks = _fsql.Select<LinkEntity>().ToList();
                var activeIds = activeLinks.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
                var activeByUrl = activeLinks
                    .GroupBy(l => l.NormalizedUrl, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

                var nowOffset = DateTimeOffset.UtcNow;
                var now = nowOffset.UtcDateTime;
                var nextSortOrder = NextLinkSortOrder();
                VirtualFolderWriteState? virtualFolderState = null;
                var isWeeklySource = LinkSyncKinds.IsWeekly(source.Kind);
                var folderLayout = WeeklyFolderLayouts.NormalizeForSource(source.Kind, source.FolderLayout);
                var baseSegments = FolderPaths.FromLegacyPath(source.TargetFolder ?? string.Empty);
                if (baseSegments.Count == 0)
                    baseSegments.Add(string.IsNullOrWhiteSpace(source.Name) ? "Synced Links" : source.Name.Trim());
                var folderCache = new Dictionary<string, VirtualFolderEntity?>(StringComparer.Ordinal);

                VirtualFolderEntity? ResolveTargetFolder(SyncItemEntity item)
                {
                    virtualFolderState ??= new VirtualFolderWriteState(_fsql);
                    var segments = new List<string>(baseSegments);
                    if (isWeeklySource)
                    {
                        switch (folderLayout)
                        {
                            case WeeklyFolderLayouts.Year:
                                if (item.IssueYear is >= 1 and <= 9999)
                                    segments.Add(item.IssueYear.Value.ToString("0000", CultureInfo.InvariantCulture));
                                break;
                            case WeeklyFolderLayouts.Month:
                                if (item.IssueYear is >= 1 and <= 9999 && item.IssueMonth is >= 1 and <= 12)
                                {
                                    segments.Add(
                                        item.IssueYear.Value.ToString("0000", CultureInfo.InvariantCulture) + "-" +
                                        item.IssueMonth.Value.ToString("00", CultureInfo.InvariantCulture));
                                }
                                break;
                            case WeeklyFolderLayouts.Issue:
                                var issueFolder = BuildWeeklyIssueFolderName(item);
                                if (issueFolder.Length > 0)
                                    segments.Add(issueFolder);
                                break;
                            case WeeklyFolderLayouts.Flat:
                            default:
                                break;
                        }
                    }

                    var key = FolderPaths.ToKey(segments);
                    if (folderCache.TryGetValue(key, out var cached))
                        return cached;
                    var folder = virtualFolderState.EnsureChain(segments, now);
                    folderCache[key] = folder;
                    return folder;
                }

                foreach (var item in items)
                {
                    ct.ThrowIfCancellationRequested();
                    if (item.IsInSource == false)
                    {
                        skipped++;
                        continue;
                    }

                    var mergedId = item.MergedLinkId ?? string.Empty;
                    if (mergedId.Length > 0 && activeIds.Contains(mergedId))
                    {
                        skipped++;
                        continue;
                    }

                    if (!UrlNormalizer.TryNormalize(item.Url, out var normalized, out var uri) || uri is null)
                    {
                        skipped++;
                        continue;
                    }

                    if (activeByUrl.TryGetValue(normalized, out var existingLink))
                    {
                        // Collision with an existing library link: don't duplicate or move it. Add a
                        // reference-counted virtual folder membership so the sync folder shares it.
                        var sharedFolder = ResolveTargetFolder(item);
                        if (sharedFolder is not null &&
                            AddVirtualMembershipCore(_fsql, sharedFolder, existingLink, now))
                        {
                            shared++;
                        }
                        item.Url = uri.ToString();
                        item.NormalizedUrl = normalized;
                        item.MergedLinkId = existingLink.Id;
                        item.MergedAtUtc = now;
                        _fsql.Update<SyncItemEntity>().SetSource(item).ExecuteAffrows();
                        existing++;
                        continue;
                    }

                    var targetFolder = ResolveTargetFolder(item);
                    var topics = DeserializeTopics(item.TopicsJson);
                    var title = !string.IsNullOrWhiteSpace(item.Title)
                        ? item.Title.Trim()
                        : !string.IsNullOrWhiteSpace(item.Owner) && !string.IsNullOrWhiteSpace(item.RepoName)
                            ? $"{item.Owner}/{item.RepoName}"
                            : UrlNormalizer.GetDomain(uri.ToString());
                    // Weekly sources contain arbitrary web links; only links that actually point at
                    // a GitHub repository get GitHub metadata and tags.
                    var repoOwner = string.Empty;
                    var repoName = string.Empty;
                    var isGitHub = GitHubUrl.TryParseRepo(uri.ToString(), out repoOwner, out repoName);
                    if (!isGitHub && LinkSyncKinds.IsGitHubList(source.Kind))
                    {
                        var itemOwner = (item.Owner ?? string.Empty).Trim();
                        var itemRepo = (item.RepoName ?? string.Empty).Trim();
                        if (itemOwner.Length > 0 && itemRepo.Length > 0)
                        {
                            isGitHub = true;
                            repoOwner = itemOwner;
                            repoName = itemRepo;
                        }
                    }
                    var link = new LinkRecord
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Url = uri.ToString(),
                        NormalizedUrl = normalized,
                        Title = Truncate(title, 1024),
                        Description = item.Description ?? string.Empty,
                        FolderId = string.Empty,
                        FolderPath = string.Empty,
                        ReferenceCount = 0,
                        HasBaseReference = false,
                        SortOrder = nextSortOrder++,
                        SourceBrowser = source.Kind,
                        SourceFile = Truncate(source.Name, 512),
                        Domain = UrlNormalizer.GetDomain(uri.ToString()),
                        CreatedAtUtc = nowOffset,
                        ImportedAtUtc = nowOffset,
                        AnalysisStatus = AnalysisStatus.New,
                        IsGitHub = isGitHub,
                        GitHubOwner = isGitHub ? repoOwner : string.Empty,
                        GitHubRepo = isGitHub ? repoName : string.Empty,
                        GitHubDescription = isGitHub ? item.Description ?? string.Empty : string.Empty,
                        GitHubStars = isGitHub ? item.Stars ?? 0 : 0,
                        GitHubForks = isGitHub ? item.Forks ?? 0 : 0,
                        GitHubLanguage = isGitHub ? item.Language ?? string.Empty : string.Empty,
                        GitHubTopics = isGitHub ? topics : [],
                        GitHubLicense = isGitHub ? item.License ?? string.Empty : string.Empty,
                        GitHubHomepage = isGitHub ? item.Homepage ?? string.Empty : string.Empty,
                        GitHubDefaultBranch = isGitHub ? item.DefaultBranch ?? string.Empty : string.Empty,
                        GitHubHtmlUrl = isGitHub ? (string.IsNullOrWhiteSpace(item.HtmlUrl) ? uri.ToString() : item.HtmlUrl) : string.Empty,
                        GitHubArchived = isGitHub && (item.Archived ?? false),
                        GitHubSyncedAtUtc = isGitHub ? nowOffset : null,
                        GitHubDmca = false,
                    };
                    var linkEntity = ToEntity(link);
                    _fsql.Insert(linkEntity).ExecuteAffrows();
                    if (targetFolder is not null &&
                        AddVirtualMembershipCore(_fsql, targetFolder, linkEntity, now))
                    {
                        // New synced links live only in virtual folders; their single membership
                        // provides the first reference (reference count 1).
                    }

                    if (isGitHub)
                    {
                        var ghTags = new List<string> { "github" };
                        if (!string.IsNullOrWhiteSpace(link.GitHubLanguage))
                            ghTags.Add(link.GitHubLanguage);
                        ghTags.AddRange(topics.Take(4));
                        var tags = TagNormalizer.Normalize(ghTags);
                        if (tags.Count > 0)
                            ReplaceTagsCore(link.Id, TagSources.GitHub, tags);
                    }

                    activeIds.Add(link.Id);
                    activeByUrl[normalized] = linkEntity;
                    item.Url = uri.ToString();
                    item.NormalizedUrl = normalized;
                    item.MergedLinkId = link.Id;
                    item.MergedAtUtc = now;
                    _fsql.Update<SyncItemEntity>().SetSource(item).ExecuteAffrows();
                    addedIds.Add(link.Id);
                    added++;
                }
            });
            return new SyncMergeResult(added, existing, skipped, addedIds, shared);
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Mapping helpers
    // ---------------------------------------------------------------------

    private static SyncSourceRecord ToSyncSourceRecord(SyncSourceEntity entity, int itemCount, int mergedCount) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Kind = LinkSyncKinds.Normalize(entity.Kind),
        Owner = entity.Owner ?? string.Empty,
        TargetFolder = entity.TargetFolder ?? string.Empty,
        SyncMode = SyncModes.Normalize(entity.SyncMode),
        IntervalHours = SyncModes.NormalizeIntervalHours(entity.IntervalHours ?? 24),
        IncludeForks = entity.IncludeForks ?? false,
        OnlyGitHubRepos = entity.OnlyGitHubRepos ?? false,
        FolderLayout = WeeklyFolderLayouts.NormalizeForSource(entity.Kind, entity.FolderLayout),
        LastAttemptAtUtc = entity.LastAttemptAtUtc is null ? null : FromDbDate(entity.LastAttemptAtUtc.Value),
        LastSyncAtUtc = entity.LastSyncAtUtc is null ? null : FromDbDate(entity.LastSyncAtUtc.Value),
        LastSyncError = entity.LastSyncError ?? string.Empty,
        LastSyncNewCount = entity.LastSyncNewCount ?? 0,
        LastSyncRemovedCount = entity.LastSyncRemovedCount ?? 0,
        CreatedAtUtc = FromDbDate(entity.CreatedAtUtc),
        UpdatedAtUtc = FromDbDate(entity.UpdatedAtUtc),
        ItemCount = itemCount,
        MergedCount = mergedCount,
        PendingCount = Math.Max(0, itemCount - mergedCount),
    };

    private static SyncItemRecord ToSyncItemRecord(
        SyncItemEntity entity,
        HashSet<string> activeLinkIds,
        IReadOnlyDictionary<string, string> activeLinksByUrl)
    {
        var mergedId = entity.MergedLinkId ?? string.Empty;
        DateTimeOffset? mergedAt = null;
        if (mergedId.Length > 0 && activeLinkIds.Contains(mergedId))
            mergedAt = entity.MergedAtUtc is null ? null : FromDbDate(entity.MergedAtUtc.Value);
        else
            mergedId = string.Empty;

        var existingId = activeLinksByUrl.TryGetValue(entity.NormalizedUrl, out var id) ? id : string.Empty;
        return new SyncItemRecord
        {
            Id = entity.Id,
            SourceId = entity.SourceId,
            Url = entity.Url,
            NormalizedUrl = entity.NormalizedUrl,
            Title = entity.Title ?? string.Empty,
            Description = entity.Description ?? string.Empty,
            FullName = entity.FullName ?? string.Empty,
            Owner = entity.Owner ?? string.Empty,
            RepoName = entity.RepoName ?? string.Empty,
            Stars = entity.Stars ?? 0,
            Forks = entity.Forks ?? 0,
            Language = entity.Language ?? string.Empty,
            Topics = DeserializeTopics(entity.TopicsJson),
            License = entity.License ?? string.Empty,
            Homepage = entity.Homepage ?? string.Empty,
            DefaultBranch = entity.DefaultBranch ?? string.Empty,
            HtmlUrl = entity.HtmlUrl ?? string.Empty,
            Archived = entity.Archived ?? false,
            IsFork = entity.IsFork ?? false,
            IsInSource = entity.IsInSource ?? true,
            SortOrder = entity.SortOrder ?? 0,
            IssueTitle = entity.IssueTitle ?? string.Empty,
            IssueNumber = entity.IssueNumber,
            Section = entity.Section ?? string.Empty,
            IssueYear = entity.IssueYear,
            IssueMonth = entity.IssueMonth,
            StarredAtUtc = entity.StarredAtUtc is null ? null : FromDbDate(entity.StarredAtUtc.Value),
            RemoteUpdatedAtUtc = entity.RemoteUpdatedAtUtc is null ? null : FromDbDate(entity.RemoteUpdatedAtUtc.Value),
            FirstSeenAtUtc = FromDbDate(entity.FirstSeenAtUtc),
            LastSeenAtUtc = FromDbDate(entity.LastSeenAtUtc),
            MergedLinkId = mergedId,
            MergedAtUtc = mergedAt,
            ExistingLinkId = existingId,
        };
    }

    private static void ApplyItemToEntity(SyncItemRecord item, SyncItemEntity entity)
    {
        entity.Url = item.Url;
        entity.NormalizedUrl = item.NormalizedUrl;
        entity.Title = Truncate(item.Title ?? string.Empty, 1024);
        entity.Description = item.Description ?? string.Empty;
        entity.FullName = Truncate(item.FullName ?? string.Empty, 512);
        entity.Owner = Truncate(item.Owner ?? string.Empty, 128);
        entity.RepoName = Truncate(item.RepoName ?? string.Empty, 256);
        entity.Stars = item.Stars;
        entity.Forks = item.Forks;
        entity.Language = Truncate(item.Language ?? string.Empty, 64);
        entity.TopicsJson = JsonSerializer.Serialize(item.Topics ?? []);
        entity.License = Truncate(item.License ?? string.Empty, 64);
        entity.Homepage = Truncate(item.Homepage ?? string.Empty, 512);
        entity.DefaultBranch = Truncate(item.DefaultBranch ?? string.Empty, 128);
        entity.HtmlUrl = Truncate(item.HtmlUrl ?? string.Empty, 512);
        entity.Archived = item.Archived;
        entity.IsFork = item.IsFork;
        entity.IssueTitle = string.IsNullOrWhiteSpace(item.IssueTitle) ? null : Truncate(item.IssueTitle, 256);
        entity.IssueNumber = item.IssueNumber;
        entity.Section = string.IsNullOrWhiteSpace(item.Section) ? null : Truncate(item.Section, 128);
        entity.IssueYear = item.IssueYear is >= 1 and <= 9999 ? item.IssueYear : null;
        entity.IssueMonth = item.IssueMonth is >= 1 and <= 12 ? item.IssueMonth : null;
        entity.StarredAtUtc = item.StarredAtUtc?.UtcDateTime;
        entity.RemoteUpdatedAtUtc = item.RemoteUpdatedAtUtc?.UtcDateTime;
    }

    private static string DefaultSyncSourceName(string kind)
        => LinkSyncKinds.Normalize(kind) switch
        {
            LinkSyncKinds.GitHubRepos => "GitHub Repositories",
            LinkSyncKinds.HelloGitHubWeekly => "HelloGitHub Weekly",
            LinkSyncKinds.RuanYifengWeekly => "Ruan Yifeng Weekly",
            LinkSyncKinds.EryajfWeekly => "Learning Weekly",
            _ => "GitHub Stars",
        };

    private static string BuildWeeklyIssueFolderName(SyncItemEntity item)
    {
        var title = (item.IssueTitle ?? string.Empty).Trim();
        if (title.Length == 0)
            return item.IssueNumber is { } number ? $"#{number.ToString(CultureInfo.InvariantCulture)}" : string.Empty;

        var builder = new StringBuilder(title.Length);
        foreach (var ch in title)
        {
            if (ch < 32 || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                builder.Append(' ');
            else
                builder.Append(ch);
        }
        var cleaned = Regex.Replace(builder.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0)
            return item.IssueNumber is { } fallback ? $"#{fallback.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
        if (cleaned.Length > 96)
            cleaned = cleaned[..96].TrimEnd();
        return cleaned;
    }

    private static string NormalizeFolder(string? folder)
        => Truncate((folder ?? string.Empty).Trim(), 512);

    private static string Truncate(string? value, int maxLength)
    {
        var text = (value ?? string.Empty).Trim();
        return text.Length <= maxLength ? text : text[..maxLength];
    }
}
