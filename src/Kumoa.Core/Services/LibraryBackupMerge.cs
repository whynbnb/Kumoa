using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Services;

/// <summary>Outcome of merging a base library with local and remote copies.</summary>
public sealed record LibraryBackupMergeResult(
    LibraryBackup Backup,
    LibrarySyncChanges Changes,
    int Conflicts);

/// <summary>
/// Three-way merge for portable library backups. It is used by folder/Samba synchronization when
/// both sides changed since the last synchronized base: links/folders added on either side are
/// kept, deletions propagate only when the other side did not modify the item, tags and virtual
/// folder memberships are merged as sets, and conflicting scalar edits prefer the local copy while
/// reporting a conflict count. Duplicate URLs (different ids on two devices) are folded into one
/// link and memberships are re-pointed.
/// </summary>
public static class LibraryBackupMerge
{
    private sealed record MembershipKey(string VirtualFolderId, string LinkId);

    public static LibraryBackupMergeResult Merge(
        LibraryBackup? baseBackup,
        LibraryBackup local,
        LibraryBackup remote)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);

        var conflicts = 0;
        var duplicatesMerged = 0;

        var baseFolders = MapFolders(baseBackup);
        var localFolders = MapFolders(local);
        var remoteFolders = MapFolders(remote);
        var mergedFolders = MergeFolderMap(baseFolders, localFolders, remoteFolders, ref conflicts);
        var folderRemap = new Dictionary<string, string>(StringComparer.Ordinal);
        var finalFolders = FinalizeFolders(mergedFolders, baseFolders.Keys.ToHashSet(StringComparer.Ordinal), folderRemap);
        var finalFolderIds = finalFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var folderPaths = ComputeFolderPaths(finalFolders);

        var baseVirtual = MapVirtualFolders(baseBackup);
        var localVirtual = MapVirtualFolders(local);
        var remoteVirtual = MapVirtualFolders(remote);
        var mergedVirtual = MergeVirtualFolderMap(baseVirtual, localVirtual, remoteVirtual, ref conflicts);
        var virtualRemap = new Dictionary<string, string>(StringComparer.Ordinal);
        var finalVirtualFolders = FinalizeVirtualFolders(mergedVirtual, baseVirtual.Keys.ToHashSet(StringComparer.Ordinal), virtualRemap);
        var finalVirtualIds = finalVirtualFolders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);

        var baseLinks = MapLinks(baseBackup);
        var localLinks = MapLinks(local);
        var remoteLinks = MapLinks(remote);
        var mergedLinks = MergeLinkMap(baseLinks, localLinks, remoteLinks, ref conflicts);
        var linkRemap = DeduplicateLinkUrls(mergedLinks, baseLinks, ref duplicatesMerged);

        // Memberships are rebuilt after id remapping so duplicate links/folders merge their references.
        var baseMemberships = MapMemberships(baseBackup, linkRemap, virtualRemap, finalVirtualIds);
        var localMemberships = MapMemberships(local, linkRemap, virtualRemap, finalVirtualIds);
        var remoteMemberships = MapMemberships(remote, linkRemap, virtualRemap, finalVirtualIds);
        var finalMemberships = MergeMembershipMap(baseMemberships, localMemberships, remoteMemberships, ref conflicts);

        // Drop memberships whose links/folders did not survive duplicate folding.
        var finalLinkIds = mergedLinks.Keys.ToHashSet(StringComparer.Ordinal);
        var membershipsByLink = finalMemberships.Values
            .Where(m => finalVirtualIds.Contains(m.VirtualFolderId) && finalLinkIds.Contains(m.LinkId))
            .GroupBy(m => m.LinkId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        foreach (var pair in mergedLinks)
        {
            var link = pair.Value.Link;
            if (!string.IsNullOrEmpty(link.FolderId))
            {
                var folderId = ResolveRemap(link.FolderId, folderRemap);
                if (finalFolderIds.Contains(folderId))
                {
                    link.FolderId = folderId;
                    link.FolderPath = folderPaths.GetValueOrDefault(folderId, string.Empty);
                }
                else
                {
                    link.FolderId = string.Empty;
                    link.FolderPath = string.Empty;
                    link.HasBaseReference = true;
                }
            }
            else
            {
                link.FolderPath = string.Empty;
            }

            var memberships = membershipsByLink.GetValueOrDefault(pair.Key) ?? [];
            if (memberships.Count == 0 && !link.HasBaseReference)
                link.HasBaseReference = true;
            var virtualReferences = memberships.Sum(m => Math.Max(1, m.RefCount));
            link.ReferenceCount = (link.HasBaseReference ? 1 : 0) + virtualReferences;
            if (link.ReferenceCount <= 0)
            {
                link.HasBaseReference = true;
                link.ReferenceCount = 1;
            }
            link.VirtualFolderIds = [];
            link.VirtualFolderPaths = [];
        }

        var merged = new LibraryBackup
        {
            FormatVersion = LibraryBackupCodec.SupportedFormatVersion,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Kind = "sync",
            Label = string.Empty,
            Folders = finalFolders,
            VirtualFolders = finalVirtualFolders,
            VirtualFolderLinks = finalMemberships.Values
                .Where(m => finalVirtualIds.Contains(m.VirtualFolderId) && finalLinkIds.Contains(m.LinkId))
                .OrderBy(m => m.VirtualFolderId, StringComparer.Ordinal)
                .ThenBy(m => m.LinkId, StringComparer.Ordinal)
                .ToList(),
            Links = mergedLinks.Values
                .Select(l => new BackupLink
                {
                    Link = l.Link,
                    TagSources = l.TagSources,
                })
                .OrderBy(l => l.Link.Id, StringComparer.Ordinal)
                .ToList(),
        };

        var changes = ComputeChanges(local, merged, duplicatesMerged);
        return new LibraryBackupMergeResult(merged, changes, conflicts);
    }

    // ---------------------------------------------------------------------
    // Maps and normalization
    // ---------------------------------------------------------------------

    private static Dictionary<string, BackupFolder> MapFolders(LibraryBackup? backup)
    {
        var map = new Dictionary<string, BackupFolder>(StringComparer.Ordinal);
        foreach (var folder in backup?.Folders ?? [])
        {
            if (folder is null || string.IsNullOrWhiteSpace(folder.Id) || string.IsNullOrWhiteSpace(folder.Name))
                continue;
            map[folder.Id] = new BackupFolder
            {
                Id = folder.Id,
                ParentId = folder.ParentId ?? string.Empty,
                Name = folder.Name.Trim(),
                SortOrder = folder.SortOrder,
                Depth = folder.Depth,
                ImportedAtUtc = folder.ImportedAtUtc,
            };
        }
        return map;
    }

    private static Dictionary<string, BackupVirtualFolder> MapVirtualFolders(LibraryBackup? backup)
    {
        var map = new Dictionary<string, BackupVirtualFolder>(StringComparer.Ordinal);
        foreach (var folder in backup?.VirtualFolders ?? [])
        {
            if (folder is null || string.IsNullOrWhiteSpace(folder.Id) || string.IsNullOrWhiteSpace(folder.Name))
                continue;
            map[folder.Id] = new BackupVirtualFolder
            {
                Id = folder.Id,
                ParentId = folder.ParentId ?? string.Empty,
                Name = folder.Name.Trim(),
                SortOrder = folder.SortOrder,
                Depth = folder.Depth,
                ImportedAtUtc = folder.ImportedAtUtc,
                IncludeInTotalsAndAnalysis = folder.IncludeInTotalsAndAnalysis,
            };
        }
        return map;
    }

    private static Dictionary<string, BackupLink> MapLinks(LibraryBackup? backup)
    {
        var map = new Dictionary<string, BackupLink>(StringComparer.Ordinal);
        foreach (var entry in backup?.Links ?? [])
        {
            if (entry?.Link is null || string.IsNullOrWhiteSpace(entry.Link.Id))
                continue;
            var link = entry.Link.Clone();
            var assignments = LibraryBackupCodec.NormalizeTagAssignments(entry.TagSources, link.Tags);
            link.Tags = LibraryBackupCodec.NormalizeTagNames(assignments, link.Tags);
            map[link.Id] = new BackupLink
            {
                Link = link,
                TagSources = assignments,
            };
        }
        return map;
    }

    private static Dictionary<MembershipKey, BackupVirtualFolderLink> MapMemberships(
        LibraryBackup? backup,
        Dictionary<string, string> linkRemap,
        Dictionary<string, string> virtualRemap,
        HashSet<string> validVirtualIds)
    {
        var map = new Dictionary<MembershipKey, BackupVirtualFolderLink>();
        foreach (var membership in backup?.VirtualFolderLinks ?? [])
        {
            if (membership is null || string.IsNullOrWhiteSpace(membership.VirtualFolderId) || string.IsNullOrWhiteSpace(membership.LinkId))
                continue;
            var folderId = ResolveRemap(membership.VirtualFolderId, virtualRemap);
            var linkId = ResolveRemap(membership.LinkId, linkRemap);
            if (!validVirtualIds.Contains(folderId))
                continue;
            var key = new MembershipKey(folderId, linkId);
            var refCount = Math.Max(1, membership.RefCount);
            if (map.TryGetValue(key, out var existing))
            {
                if (refCount > existing.RefCount)
                    existing.RefCount = refCount;
                continue;
            }
            map[key] = new BackupVirtualFolderLink
            {
                VirtualFolderId = folderId,
                LinkId = linkId,
                RefCount = refCount,
                AddedAtUtc = membership.AddedAtUtc,
            };
        }
        return map;
    }

    // ---------------------------------------------------------------------
    // Three-way merges for folders and links
    // ---------------------------------------------------------------------

    private static Dictionary<string, BackupFolder> MergeFolderMap(
        Dictionary<string, BackupFolder> baseMap,
        Dictionary<string, BackupFolder> localMap,
        Dictionary<string, BackupFolder> remoteMap,
        ref int conflicts)
    {
        var result = new Dictionary<string, BackupFolder>(StringComparer.Ordinal);
        foreach (var id in baseMap.Keys.Concat(localMap.Keys).Concat(remoteMap.Keys).Distinct(StringComparer.Ordinal))
        {
            baseMap.TryGetValue(id, out var b);
            localMap.TryGetValue(id, out var l);
            remoteMap.TryGetValue(id, out var r);
            if (l is not null && r is not null)
            {
                var lChanged = b is null || !FolderEquals(l, b);
                var rChanged = b is null || !FolderEquals(r, b);
                BackupFolder chosen;
                if (!lChanged)
                {
                    chosen = r;
                }
                else if (!rChanged || FolderEquals(l, r))
                {
                    chosen = l;
                }
                else
                {
                    conflicts++;
                    chosen = l;
                }
                result[id] = CloneFolder(chosen);
            }
            else if (l is not null)
            {
                if (b is null)
                {
                    result[id] = CloneFolder(l);
                }
                else if (!FolderEquals(l, b))
                {
                    conflicts++;
                    result[id] = CloneFolder(l);
                }
            }
            else if (r is not null)
            {
                if (b is null)
                {
                    result[id] = CloneFolder(r);
                }
                else if (!FolderEquals(r, b))
                {
                    conflicts++;
                    result[id] = CloneFolder(r);
                }
            }
        }
        return result;
    }

    private static Dictionary<string, BackupVirtualFolder> MergeVirtualFolderMap(
        Dictionary<string, BackupVirtualFolder> baseMap,
        Dictionary<string, BackupVirtualFolder> localMap,
        Dictionary<string, BackupVirtualFolder> remoteMap,
        ref int conflicts)
    {
        var result = new Dictionary<string, BackupVirtualFolder>(StringComparer.Ordinal);
        foreach (var id in baseMap.Keys.Concat(localMap.Keys).Concat(remoteMap.Keys).Distinct(StringComparer.Ordinal))
        {
            baseMap.TryGetValue(id, out var b);
            localMap.TryGetValue(id, out var l);
            remoteMap.TryGetValue(id, out var r);
            if (l is not null && r is not null)
            {
                var lChanged = b is null || !VirtualFolderEquals(l, b);
                var rChanged = b is null || !VirtualFolderEquals(r, b);
                BackupVirtualFolder chosen;
                if (!lChanged)
                {
                    chosen = r;
                }
                else if (!rChanged || VirtualFolderEquals(l, r))
                {
                    chosen = l;
                }
                else
                {
                    conflicts++;
                    chosen = l;
                }
                result[id] = CloneVirtualFolder(chosen);
            }
            else if (l is not null)
            {
                if (b is null)
                {
                    result[id] = CloneVirtualFolder(l);
                }
                else if (!VirtualFolderEquals(l, b))
                {
                    conflicts++;
                    result[id] = CloneVirtualFolder(l);
                }
            }
            else if (r is not null)
            {
                if (b is null)
                {
                    result[id] = CloneVirtualFolder(r);
                }
                else if (!VirtualFolderEquals(r, b))
                {
                    conflicts++;
                    result[id] = CloneVirtualFolder(r);
                }
            }
        }
        return result;
    }

    private static Dictionary<string, BackupLink> MergeLinkMap(
        Dictionary<string, BackupLink> baseMap,
        Dictionary<string, BackupLink> localMap,
        Dictionary<string, BackupLink> remoteMap,
        ref int conflicts)
    {
        var result = new Dictionary<string, BackupLink>(StringComparer.Ordinal);
        foreach (var id in baseMap.Keys.Concat(localMap.Keys).Concat(remoteMap.Keys).Distinct(StringComparer.Ordinal))
        {
            baseMap.TryGetValue(id, out var b);
            localMap.TryGetValue(id, out var l);
            remoteMap.TryGetValue(id, out var r);
            BackupLink? chosen = null;
            if (l is not null && r is not null)
            {
                var lChanged = b is null || !LinkEquals(l, b);
                var rChanged = b is null || !LinkEquals(r, b);
                if (!lChanged)
                {
                    chosen = CloneLink(r);
                }
                else if (!rChanged || LinkEquals(l, r))
                {
                    chosen = CloneLink(l);
                }
                else
                {
                    conflicts++;
                    chosen = MergeTwoChangedLinks(b, l, r);
                }
                chosen.TagSources = MergeTagAssignments(b, l, r);
                chosen.Link.Tags = LibraryBackupCodec.NormalizeTagNames(chosen.TagSources, chosen.Link.Tags);
            }
            else if (l is not null)
            {
                if (b is null)
                {
                    chosen = CloneLink(l);
                }
                else if (!LinkEquals(l, b))
                {
                    conflicts++;
                    chosen = CloneLink(l);
                }
            }
            else if (r is not null)
            {
                if (b is null)
                {
                    chosen = CloneLink(r);
                }
                else if (!LinkEquals(r, b))
                {
                    conflicts++;
                    chosen = CloneLink(r);
                }
            }

            if (chosen is not null)
                result[id] = chosen;
        }
        return result;
    }

    private static Dictionary<MembershipKey, BackupVirtualFolderLink> MergeMembershipMap(
        Dictionary<MembershipKey, BackupVirtualFolderLink> baseMap,
        Dictionary<MembershipKey, BackupVirtualFolderLink> localMap,
        Dictionary<MembershipKey, BackupVirtualFolderLink> remoteMap,
        ref int conflicts)
    {
        var result = new Dictionary<MembershipKey, BackupVirtualFolderLink>();
        foreach (var key in baseMap.Keys.Concat(localMap.Keys).Concat(remoteMap.Keys).Distinct())
        {
            baseMap.TryGetValue(key, out var b);
            localMap.TryGetValue(key, out var l);
            remoteMap.TryGetValue(key, out var r);
            BackupVirtualFolderLink? chosen = null;
            if (l is not null && r is not null)
            {
                var bExists = b is not null;
                var lChanged = !bExists || l.RefCount != b!.RefCount;
                var rChanged = !bExists || r.RefCount != b!.RefCount;
                if (!lChanged)
                {
                    chosen = CloneMembership(r);
                }
                else if (!rChanged || l.RefCount == r.RefCount)
                {
                    chosen = CloneMembership(l);
                }
                else
                {
                    conflicts++;
                    chosen = CloneMembership(l.RefCount >= r.RefCount ? l : r);
                }
            }
            else if (l is not null)
            {
                if (b is null)
                {
                    chosen = CloneMembership(l);
                }
                else if (l.RefCount != b.RefCount)
                {
                    conflicts++;
                    chosen = CloneMembership(l);
                }
            }
            else if (r is not null)
            {
                if (b is null)
                {
                    chosen = CloneMembership(r);
                }
                else if (r.RefCount != b.RefCount)
                {
                    conflicts++;
                    chosen = CloneMembership(r);
                }
            }

            if (chosen is not null)
                result[key] = chosen;
        }
        return result;
    }

    private static List<BackupTagAssignment> MergeTagAssignments(BackupLink? baseLink, BackupLink local, BackupLink remote)
    {
        var baseMap = TagMap(baseLink);
        var localMap = TagMap(local);
        var remoteMap = TagMap(remote);
        var result = new List<BackupTagAssignment>();
        foreach (var key in baseMap.Keys.Concat(localMap.Keys).Concat(remoteMap.Keys).Distinct(StringComparer.Ordinal))
        {
            var inBase = baseMap.ContainsKey(key);
            var inLocal = localMap.ContainsKey(key);
            var inRemote = remoteMap.ContainsKey(key);
            if (inLocal && inRemote)
            {
                result.Add(localMap[key]);
            }
            else if (inLocal && !inBase)
            {
                result.Add(localMap[key]);
            }
            else if (inRemote && !inBase)
            {
                result.Add(remoteMap[key]);
            }
        }
        return LibraryBackupCodec.NormalizeTagAssignments(result, null);
    }

    private static Dictionary<string, BackupTagAssignment> TagMap(BackupLink? link)
    {
        var map = new Dictionary<string, BackupTagAssignment>(StringComparer.Ordinal);
        if (link is null)
            return map;
        foreach (var assignment in LibraryBackupCodec.NormalizeTagAssignments(link.TagSources, link.Link.Tags))
        {
            var key = TagKey(assignment);
            map[key] = assignment;
        }
        return map;
    }

    private static string TagKey(BackupTagAssignment assignment)
        => $"{LibraryBackupCodec.NormalizeTagSource(assignment.Source)}\u001f{assignment.Tag.ToLowerInvariant()}";

    private static BackupLink ChooseLink(BackupLink local, BackupLink remote)
    {
        var localTime = LatestActivity(local.Link);
        var remoteTime = LatestActivity(remote.Link);
        return remoteTime > localTime ? remote : local;
    }

    private static readonly HashSet<string> LinkMergeExcludedProperties = new(StringComparer.Ordinal)
    {
        nameof(LinkRecord.Id),
        nameof(LinkRecord.FolderPath),
        nameof(LinkRecord.VirtualFolderIds),
        nameof(LinkRecord.VirtualFolderPaths),
        nameof(LinkRecord.ReferenceCount),
        nameof(LinkRecord.HasBaseReference),
        nameof(LinkRecord.Tags),
        nameof(LinkRecord.GitHubTopics),
        nameof(LinkRecord.GitHubLanguages),
    };

    /// <summary>
    /// Field-level merge for a link changed on both sides with different results. Fields changed on
    /// only one side are combined (for example A's new summary plus B's favorite flag); fields
    /// changed differently on both sides keep the side with newer activity.
    /// </summary>
    private static BackupLink MergeTwoChangedLinks(BackupLink? baseLink, BackupLink local, BackupLink remote)
    {
        var winner = ChooseLink(local, remote);
        var loser = ReferenceEquals(winner, local) ? remote : local;
        var merged = CloneLink(winner);
        var target = merged.Link;
        var winnerLink = winner.Link;
        var loserLink = loser.Link;
        var baseRecord = baseLink?.Link;

        if (baseRecord is not null)
        {
            foreach (var property in typeof(LinkRecord).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (!property.CanRead || !property.CanWrite ||
                    LinkMergeExcludedProperties.Contains(property.Name))
                    continue;
                var winnerValue = property.GetValue(winnerLink);
                var loserValue = property.GetValue(loserLink);
                var baseValue = property.GetValue(baseRecord);
                if (!Equals(winnerValue, loserValue) &&
                    Equals(winnerValue, baseValue) &&
                    !Equals(loserValue, baseValue))
                {
                    property.SetValue(target, loserValue);
                }
            }

            if (winnerLink.GitHubTopics.SequenceEqual(baseRecord.GitHubTopics) &&
                !loserLink.GitHubTopics.SequenceEqual(baseRecord.GitHubTopics))
                target.GitHubTopics = [.. loserLink.GitHubTopics];
            if (winnerLink.GitHubLanguages.SequenceEqual(baseRecord.GitHubLanguages) &&
                !loserLink.GitHubLanguages.SequenceEqual(baseRecord.GitHubLanguages))
                target.GitHubLanguages = [.. loserLink.GitHubLanguages];
        }
        else
        {
            target.IsFavorite |= loserLink.IsFavorite;
            if (string.IsNullOrWhiteSpace(target.Description)) target.Description = loserLink.Description;
            if (string.IsNullOrWhiteSpace(target.Category)) target.Category = loserLink.Category;
            if (string.IsNullOrWhiteSpace(target.FolderId)) target.FolderId = loserLink.FolderId;
            if (string.IsNullOrWhiteSpace(target.Summary) && !string.IsNullOrWhiteSpace(loserLink.Summary))
                CopyAnalysis(target, loserLink);
            if (!target.IsGitHub && loserLink.IsGitHub)
                CopyGitHub(target, loserLink);
        }

        merged.TagSources = [];
        return merged;
    }

    private static DateTimeOffset LatestActivity(LinkRecord link)
    {
        var latest = DateTimeOffset.MinValue;
        void Consider(DateTimeOffset? value)
        {
            if (value is { } v && v > latest)
                latest = v;
        }
        Consider(link.AnalyzedAtUtc);
        Consider(link.GitHubSyncedAtUtc);
        Consider(link.LinkHealthCheckedAtUtc);
        Consider(link.ArchivedAtUtc);
        Consider(link.ImportedAtUtc);
        Consider(link.CreatedAtUtc);
        return latest;
    }

    // ---------------------------------------------------------------------
    // Duplicate URL folding
    // ---------------------------------------------------------------------

    private static Dictionary<string, string> DeduplicateLinkUrls(
        Dictionary<string, BackupLink> links,
        Dictionary<string, BackupLink> baseLinks,
        ref int duplicatesMerged)
    {
        var remap = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = links.Values
            .GroupBy(
                l => LibraryBackupCodec.NormalizeUrlKey(l.Link.Url, l.Link.NormalizedUrl),
                StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();
        foreach (var group in groups)
        {
            var ordered = group
                .OrderByDescending(l => baseLinks.ContainsKey(l.Link.Id))
                .ThenByDescending(l => Richness(l.Link))
                .ThenByDescending(l => LatestActivity(l.Link))
                .ThenBy(l => l.Link.Id, StringComparer.Ordinal)
                .ToList();
            var survivor = ordered[0];
            foreach (var duplicate in ordered.Skip(1))
            {
                MergeDuplicateInto(survivor, duplicate);
                links.Remove(duplicate.Link.Id);
                remap[duplicate.Link.Id] = survivor.Link.Id;
                duplicatesMerged++;
            }
        }
        return remap;
    }

    private static void MergeDuplicateInto(BackupLink survivor, BackupLink other)
    {
        var tags = LibraryBackupCodec.NormalizeTagAssignments(
            survivor.TagSources.Concat(other.TagSources),
            survivor.Link.Tags.Concat(other.Link.Tags));
        survivor.TagSources = tags;
        survivor.Link.Tags = LibraryBackupCodec.NormalizeTagNames(tags, null);

        var target = survivor.Link;
        var source = other.Link;
        target.IsFavorite |= source.IsFavorite;
        target.HasBaseReference |= source.HasBaseReference;
        if (string.IsNullOrWhiteSpace(target.Title)) target.Title = source.Title;
        if (string.IsNullOrWhiteSpace(target.Description)) target.Description = source.Description;
        if (string.IsNullOrWhiteSpace(target.Category)) target.Category = source.Category;
        if (string.IsNullOrWhiteSpace(target.Domain)) target.Domain = source.Domain;
        if (string.IsNullOrWhiteSpace(target.FolderId)) target.FolderId = source.FolderId;
        if (string.IsNullOrWhiteSpace(target.Summary) && !string.IsNullOrWhiteSpace(source.Summary))
            CopyAnalysis(target, source);
        if (!target.IsGitHub && source.IsGitHub)
            CopyGitHub(target, source);
        if (target.ManualOrder is null)
            target.ManualOrder = source.ManualOrder;
        if (target.ImportedAtUtc == default || (source.ImportedAtUtc != default && source.ImportedAtUtc < target.ImportedAtUtc))
            target.ImportedAtUtc = source.ImportedAtUtc;
        if (target.CreatedAtUtc == default)
            target.CreatedAtUtc = source.CreatedAtUtc;
    }

    private static void CopyAnalysis(LinkRecord target, LinkRecord source)
    {
        target.Summary = source.Summary;
        target.Category = source.Category;
        target.AnalysisStatus = source.AnalysisStatus;
        target.AnalysisError = source.AnalysisError;
        target.AnalyzedAtUtc = source.AnalyzedAtUtc;
        target.AnalysisProviderName = source.AnalysisProviderName;
        target.AnalysisModel = source.AnalysisModel;
    }

    private static void CopyGitHub(LinkRecord target, LinkRecord source)
    {
        target.IsGitHub = source.IsGitHub;
        target.GitHubOwner = source.GitHubOwner;
        target.GitHubRepo = source.GitHubRepo;
        target.GitHubDescription = source.GitHubDescription;
        target.GitHubStars = source.GitHubStars;
        target.GitHubForks = source.GitHubForks;
        target.GitHubLanguage = source.GitHubLanguage;
        target.GitHubLanguages = [.. source.GitHubLanguages];
        target.GitHubTopics = [.. source.GitHubTopics];
        target.GitHubLicense = source.GitHubLicense;
        target.GitHubHomepage = source.GitHubHomepage;
        target.GitHubDefaultBranch = source.GitHubDefaultBranch;
        target.GitHubHtmlUrl = source.GitHubHtmlUrl;
        target.GitHubArchived = source.GitHubArchived;
        target.GitHubSyncedAtUtc = source.GitHubSyncedAtUtc;
        target.GitHubLatestReleaseTag = source.GitHubLatestReleaseTag;
        target.GitHubLatestReleaseAtUtc = source.GitHubLatestReleaseAtUtc;
        target.GitHubLatestTag = source.GitHubLatestTag;
        target.GitHubLatestTagAtUtc = source.GitHubLatestTagAtUtc;
        target.GitHubLatestCommitAtUtc = source.GitHubLatestCommitAtUtc;
        target.GitHubLatestCommitSha = source.GitHubLatestCommitSha;
        target.GitHubDmca = source.GitHubDmca;
    }

    private static int Richness(LinkRecord link)
        => (link.IsGitHub ? 8 : 0) +
           (link.IsFavorite ? 4 : 0) +
           (link.AnalysisStatus == AnalysisStatus.Done ? 4 : 0) +
           (string.IsNullOrWhiteSpace(link.Summary) ? 0 : 2) +
           Math.Min(4, link.Tags.Count) +
           (string.IsNullOrWhiteSpace(link.Description) ? 0 : 1);

    // ---------------------------------------------------------------------
    // Tree finalization and path collision cleanup
    // ---------------------------------------------------------------------

    private static List<BackupFolder> FinalizeFolders(
        Dictionary<string, BackupFolder> source,
        HashSet<string> baseIds,
        Dictionary<string, string> remap)
    {
        var folders = source.Values.ToDictionary(f => f.Id, CloneFolder, StringComparer.Ordinal);
        NormalizeParents(folders);
        while (true)
        {
            var paths = ComputeFolderPaths(folders);
            var duplicateGroup = folders.Keys
                .Select(id => (Id: id, Segments: SegmentKey(id, folders)))
                .GroupBy(x => x.Segments, StringComparer.Ordinal)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicateGroup is null)
                break;
            var ids = duplicateGroup.Select(x => x.Id).ToList();
            var survivor = ids
                .OrderByDescending(baseIds.Contains)
                .ThenBy(id => id, StringComparer.Ordinal)
                .First();
            foreach (var dropped in ids.Where(id => id != survivor))
            {
                foreach (var folder in folders.Values)
                {
                    if (string.Equals(folder.ParentId, dropped, StringComparison.Ordinal))
                        folder.ParentId = survivor;
                }
                folders.Remove(dropped);
                remap[dropped] = survivor;
            }
        }

        foreach (var key in remap.Keys.ToList())
            remap[key] = ResolveRemap(key, remap);
        var result = folders.Values.ToList();
        foreach (var folder in result)
            folder.Depth = Math.Max(0, SegmentCount(folder.Id, folders) - 1);
        return result
            .OrderBy(f => f.ParentId, StringComparer.Ordinal)
            .ThenBy(f => f.SortOrder)
            .ThenBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static List<BackupVirtualFolder> FinalizeVirtualFolders(
        Dictionary<string, BackupVirtualFolder> source,
        HashSet<string> baseIds,
        Dictionary<string, string> remap)
    {
        var folders = source.Values.ToDictionary(f => f.Id, CloneVirtualFolder, StringComparer.Ordinal);
        NormalizeVirtualParents(folders);
        while (true)
        {
            var duplicateGroup = folders.Keys
                .Select(id => (Id: id, Segments: VirtualSegmentKey(id, folders)))
                .GroupBy(x => x.Segments, StringComparer.Ordinal)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicateGroup is null)
                break;
            var ids = duplicateGroup.Select(x => x.Id).ToList();
            var survivor = ids
                .OrderByDescending(baseIds.Contains)
                .ThenBy(id => id, StringComparer.Ordinal)
                .First();
            foreach (var dropped in ids.Where(id => id != survivor))
            {
                foreach (var folder in folders.Values)
                {
                    if (string.Equals(folder.ParentId, dropped, StringComparison.Ordinal))
                        folder.ParentId = survivor;
                }
                folders.Remove(dropped);
                remap[dropped] = survivor;
            }
        }

        foreach (var key in remap.Keys.ToList())
            remap[key] = ResolveRemap(key, remap);
        foreach (var folder in folders.Values)
            folder.Depth = Math.Max(0, VirtualSegmentCount(folder.Id, folders) - 1);
        return folders.Values
            .OrderBy(f => f.ParentId, StringComparer.Ordinal)
            .ThenBy(f => f.SortOrder)
            .ThenBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static void NormalizeParents(Dictionary<string, BackupFolder> folders)
    {
        var maxPasses = folders.Count + 1;
        for (var pass = 0; pass < maxPasses; pass++)
        {
            var changed = false;
            foreach (var folder in folders.Values)
            {
                if (!string.IsNullOrEmpty(folder.ParentId) &&
                    (!folders.ContainsKey(folder.ParentId) || string.Equals(folder.ParentId, folder.Id, StringComparison.Ordinal)))
                {
                    folder.ParentId = string.Empty;
                    changed = true;
                }
            }
            foreach (var folder in folders.Values)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal) { folder.Id };
                var current = folder.ParentId;
                while (!string.IsNullOrEmpty(current) && folders.TryGetValue(current, out var parent))
                {
                    if (!visited.Add(current))
                    {
                        folder.ParentId = string.Empty;
                        changed = true;
                        break;
                    }
                    current = parent.ParentId;
                }
            }
            if (!changed)
                return;
        }
    }

    private static void NormalizeVirtualParents(Dictionary<string, BackupVirtualFolder> folders)
    {
        var maxPasses = folders.Count + 1;
        for (var pass = 0; pass < maxPasses; pass++)
        {
            var changed = false;
            foreach (var folder in folders.Values)
            {
                if (!string.IsNullOrEmpty(folder.ParentId) &&
                    (!folders.ContainsKey(folder.ParentId) || string.Equals(folder.ParentId, folder.Id, StringComparison.Ordinal)))
                {
                    folder.ParentId = string.Empty;
                    changed = true;
                }
            }
            foreach (var folder in folders.Values)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal) { folder.Id };
                var current = folder.ParentId;
                while (!string.IsNullOrEmpty(current) && folders.TryGetValue(current, out var parent))
                {
                    if (!visited.Add(current))
                    {
                        folder.ParentId = string.Empty;
                        changed = true;
                        break;
                    }
                    current = parent.ParentId;
                }
            }
            if (!changed)
                return;
        }
    }

    private static List<string> FolderSegments(string id, Dictionary<string, BackupFolder> folders)
    {
        var segments = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = id;
        while (!string.IsNullOrEmpty(current) &&
               visited.Add(current) &&
               folders.TryGetValue(current, out var folder))
        {
            segments.Insert(0, folder.Name.Trim());
            current = folder.ParentId;
        }
        return segments;
    }

    private static List<string> VirtualFolderSegments(string id, Dictionary<string, BackupVirtualFolder> folders)
    {
        var segments = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = id;
        while (!string.IsNullOrEmpty(current) &&
               visited.Add(current) &&
               folders.TryGetValue(current, out var folder))
        {
            segments.Insert(0, folder.Name.Trim());
            current = folder.ParentId;
        }
        return segments;
    }

    private static string SegmentKey(string id, Dictionary<string, BackupFolder> folders)
        => FolderPaths.ToKey(FolderSegments(id, folders));

    private static string VirtualSegmentKey(string id, Dictionary<string, BackupVirtualFolder> folders)
        => FolderPaths.ToKey(VirtualFolderSegments(id, folders));

    private static int SegmentCount(string id, Dictionary<string, BackupFolder> folders)
        => FolderSegments(id, folders).Count;

    private static int VirtualSegmentCount(string id, Dictionary<string, BackupVirtualFolder> folders)
        => VirtualFolderSegments(id, folders).Count;

    private static Dictionary<string, string> ComputeFolderPaths(Dictionary<string, BackupFolder> folders)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in folders.Keys)
            map[id] = FolderPaths.ToDisplay(FolderSegments(id, folders));
        return map;
    }

    private static Dictionary<string, string> ComputeFolderPaths(List<BackupFolder> folders)
    {
        var map = folders.ToDictionary(f => f.Id, CloneFolder, StringComparer.Ordinal);
        return ComputeFolderPaths(map);
    }

    // ---------------------------------------------------------------------
    // Equality and cloning helpers
    // ---------------------------------------------------------------------

    private static bool FolderEquals(BackupFolder a, BackupFolder b)
        => string.Equals(a.ParentId, b.ParentId, StringComparison.Ordinal) &&
           string.Equals(a.Name, b.Name, StringComparison.Ordinal) &&
           a.SortOrder == b.SortOrder;

    private static bool VirtualFolderEquals(BackupVirtualFolder a, BackupVirtualFolder b)
        => string.Equals(a.ParentId, b.ParentId, StringComparison.Ordinal) &&
           string.Equals(a.Name, b.Name, StringComparison.Ordinal) &&
           a.SortOrder == b.SortOrder &&
           a.IncludeInTotalsAndAnalysis == b.IncludeInTotalsAndAnalysis;

    private static bool LinkEquals(BackupLink a, BackupLink b)
    {
        var left = a.Link.Clone();
        var right = b.Link.Clone();
        foreach (var link in new[] { left, right })
        {
            link.VirtualFolderIds = [];
            link.VirtualFolderPaths = [];
            link.ReferenceCount = 0;
            link.FolderPath = string.Empty;
            link.Tags.Sort(StringComparer.OrdinalIgnoreCase);
            link.GitHubTopics.Sort(StringComparer.OrdinalIgnoreCase);
        }
        if (!left.ContentEquals(right))
            return false;
        var leftTags = TagMap(a).Keys.OrderBy(k => k, StringComparer.Ordinal);
        var rightTags = TagMap(b).Keys.OrderBy(k => k, StringComparer.Ordinal);
        return leftTags.SequenceEqual(rightTags, StringComparer.Ordinal);
    }

    private static BackupFolder CloneFolder(BackupFolder folder) => new()
    {
        Id = folder.Id,
        ParentId = folder.ParentId,
        Name = folder.Name,
        SortOrder = folder.SortOrder,
        Depth = folder.Depth,
        ImportedAtUtc = folder.ImportedAtUtc,
    };

    private static BackupVirtualFolder CloneVirtualFolder(BackupVirtualFolder folder) => new()
    {
        Id = folder.Id,
        ParentId = folder.ParentId,
        Name = folder.Name,
        SortOrder = folder.SortOrder,
        Depth = folder.Depth,
        ImportedAtUtc = folder.ImportedAtUtc,
        IncludeInTotalsAndAnalysis = folder.IncludeInTotalsAndAnalysis,
    };

    private static BackupLink CloneLink(BackupLink link) => new()
    {
        Link = link.Link.Clone(),
        TagSources = link.TagSources
            .Select(a => new BackupTagAssignment { Tag = a.Tag, Source = a.Source })
            .ToList(),
    };

    private static BackupVirtualFolderLink CloneMembership(BackupVirtualFolderLink membership) => new()
    {
        VirtualFolderId = membership.VirtualFolderId,
        LinkId = membership.LinkId,
        RefCount = Math.Max(1, membership.RefCount),
        AddedAtUtc = membership.AddedAtUtc,
    };

    private static string ResolveRemap(string id, Dictionary<string, string> remap)
    {
        var current = id;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (remap.TryGetValue(current, out var next) && seen.Add(current))
            current = next;
        return current;
    }

    // ---------------------------------------------------------------------
    // Change summary relative to local
    // ---------------------------------------------------------------------

    public static LibrarySyncChanges ComputeChanges(LibraryBackup local, LibraryBackup merged, int duplicatesMerged = 0)
    {
        var localLinks = MapLinks(local);
        var mergedLinks = MapLinks(merged);
        var linksAdded = mergedLinks.Keys.Count(id => !localLinks.ContainsKey(id));
        var linksRemoved = localLinks.Keys.Count(id => !mergedLinks.ContainsKey(id));
        var linksUpdated = mergedLinks.Keys.Count(id =>
            localLinks.TryGetValue(id, out var oldLink) &&
            !LinkEquals(oldLink, mergedLinks[id]));

        var localFolders = MapFolders(local);
        var mergedFolders = MapFolders(merged);
        var foldersAdded = mergedFolders.Keys.Count(id => !localFolders.ContainsKey(id));
        var foldersRemoved = localFolders.Keys.Count(id => !mergedFolders.ContainsKey(id));
        var foldersUpdated = mergedFolders.Keys.Count(id =>
            localFolders.TryGetValue(id, out var oldFolder) &&
            !FolderEquals(oldFolder, mergedFolders[id]));

        var localVirtual = MapVirtualFolders(local);
        var mergedVirtual = MapVirtualFolders(merged);
        var virtualAdded = mergedVirtual.Keys.Count(id => !localVirtual.ContainsKey(id));
        var virtualRemoved = localVirtual.Keys.Count(id => !mergedVirtual.ContainsKey(id));
        var virtualUpdated = mergedVirtual.Keys.Count(id =>
            localVirtual.TryGetValue(id, out var oldFolder) &&
            !VirtualFolderEquals(oldFolder, mergedVirtual[id]));

        return new LibrarySyncChanges(
            linksAdded,
            linksUpdated,
            linksRemoved,
            foldersAdded,
            foldersUpdated,
            foldersRemoved,
            virtualAdded,
            virtualUpdated,
            virtualRemoved,
            duplicatesMerged);
    }
}
