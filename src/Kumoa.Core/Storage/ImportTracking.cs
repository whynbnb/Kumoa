using System.Text.Json;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Storage;

internal sealed class ImportManifest
{
    public List<ImportManifestBookmark> Bookmarks { get; set; } = [];
    public List<ImportManifestFolder> Folders { get; set; } = [];
}

internal sealed class ImportManifestBookmark
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public string FolderKey { get; set; } = string.Empty;
}

internal sealed class ImportManifestFolder
{
    public string Path { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
}

/// <summary>
/// Builds the manifest of an imported bookmark collection, diffs two manifests and prunes
/// folder trees so a repeat import only processes newly added content.
/// </summary>
internal static class ImportTracking
{
    private const string KeySeparator = "\u001F";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static List<string> ResolveEntrySegments(BookmarkEntry bookmark)
        => bookmark.FolderSegments.Count > 0
            ? FolderPaths.NormalizeSegments(bookmark.FolderSegments)
            : FolderPaths.FromLegacyPath(bookmark.FolderPath);

    public static ImportManifest BuildManifest(IReadOnlyList<BookmarkEntry> bookmarks, IReadOnlyList<BookmarkFolder> folders)
    {
        var manifest = new ImportManifest();
        var folderByKey = new Dictionary<string, string>(StringComparer.Ordinal);

        void AddFolder(IReadOnlyList<string> segments)
        {
            if (segments.Count == 0)
                return;
            var key = FolderPaths.ToKey(segments);
            if (folderByKey.ContainsKey(key))
                return;
            folderByKey[key] = FolderPaths.ToDisplay(segments);
            if (segments.Count > 1)
                AddFolder(segments.Take(segments.Count - 1).ToList());
        }

        void VisitFolders(IReadOnlyList<BookmarkFolder> nodes, List<string> parentSegments)
        {
            foreach (var node in nodes)
            {
                var name = node.Name.Trim();
                if (name.Length == 0)
                {
                    VisitFolders(node.Children, parentSegments);
                    continue;
                }

                var segments = new List<string>(parentSegments) { name };
                AddFolder(segments);
                VisitFolders(node.Children, segments);
            }
        }

        VisitFolders(folders, []);

        var seenUrls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bookmark in bookmarks)
        {
            if (!UrlNormalizer.TryNormalize(bookmark.Url, out var normalized, out _))
                continue;
            if (!seenUrls.Add(normalized))
                continue;

            var segments = ResolveEntrySegments(bookmark);
            AddFolder(segments);
            manifest.Bookmarks.Add(new ImportManifestBookmark
            {
                Url = normalized,
                Title = bookmark.Title.Trim(),
                FolderPath = segments.Count == 0 ? string.Empty : FolderPaths.ToDisplay(segments),
                FolderKey = segments.Count == 0 ? string.Empty : FolderPaths.ToKey(segments),
            });
        }

        foreach (var pair in folderByKey)
            manifest.Folders.Add(new ImportManifestFolder { Key = pair.Key, Path = pair.Value });

        return manifest;
    }

    public static string SerializeManifest(ImportManifest manifest)
        => JsonSerializer.Serialize(manifest, JsonOptions);

    public static ImportManifest DeserializeManifest(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new ImportManifest();
        try
        {
            var manifest = JsonSerializer.Deserialize<ImportManifest>(json, JsonOptions);
            if (manifest is null)
                return new ImportManifest();
            manifest.Bookmarks ??= [];
            manifest.Folders ??= [];
            return manifest;
        }
        catch (JsonException)
        {
            return new ImportManifest();
        }
    }

    public static string SerializeDiff(ImportDiff diff) => JsonSerializer.Serialize(diff, JsonOptions);

    public static ImportDiff DeserializeDiff(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new ImportDiff();
        try
        {
            var diff = JsonSerializer.Deserialize<ImportDiff>(json, JsonOptions);
            if (diff is null)
                return new ImportDiff();
            diff.Added ??= [];
            diff.Removed ??= [];
            diff.Moved ??= [];
            diff.Renamed ??= [];
            diff.FoldersAdded ??= [];
            diff.FoldersRemoved ??= [];
            diff.FoldersRenamed ??= [];
            diff.FoldersMoved ??= [];
            return diff;
        }
        catch (JsonException)
        {
            return new ImportDiff();
        }
    }

    public static ImportDiff BuildDiff(ImportManifest previous, ImportManifest current)
    {
        var diff = new ImportDiff();
        var prevBookmarks = previous.Bookmarks
            .GroupBy(b => b.Url, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var curBookmarks = current.Bookmarks
            .GroupBy(b => b.Url, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var cur in curBookmarks.Values)
        {
            if (!prevBookmarks.TryGetValue(cur.Url, out var old))
            {
                diff.Added.Add(new ImportBookmarkChange
                {
                    Url = cur.Url,
                    Title = cur.Title,
                    OldTitle = cur.Title,
                    NewFolderPath = cur.FolderPath,
                });
                continue;
            }

            var folderChanged = !string.Equals(old.FolderKey, cur.FolderKey, StringComparison.Ordinal);
            var titleChanged = !string.Equals(old.Title, cur.Title, StringComparison.Ordinal);
            if (!folderChanged && !titleChanged)
                continue;

            if (folderChanged)
            {
                diff.Moved.Add(new ImportBookmarkChange
                {
                    Url = cur.Url,
                    Title = cur.Title,
                    OldTitle = old.Title,
                    OldFolderPath = old.FolderPath,
                    NewFolderPath = cur.FolderPath,
                });
            }

            if (titleChanged)
            {
                diff.Renamed.Add(new ImportBookmarkChange
                {
                    Url = cur.Url,
                    Title = cur.Title,
                    OldTitle = old.Title,
                    OldFolderPath = old.FolderPath,
                    NewFolderPath = cur.FolderPath,
                });
            }
        }

        foreach (var old in prevBookmarks.Values)
        {
            if (curBookmarks.ContainsKey(old.Url))
                continue;
            diff.Removed.Add(new ImportBookmarkChange
            {
                Url = old.Url,
                Title = old.Title,
                OldTitle = old.Title,
                OldFolderPath = old.FolderPath,
            });
        }

        DiffFolders(previous, current, diff);

        diff.Added.Sort((a, b) => string.CompareOrdinal(a.Url, b.Url));
        diff.Removed.Sort((a, b) => string.CompareOrdinal(a.Url, b.Url));
        diff.Moved.Sort((a, b) => string.CompareOrdinal(a.Url, b.Url));
        diff.Renamed.Sort((a, b) => string.CompareOrdinal(a.Url, b.Url));
        diff.FoldersAdded.Sort(StringComparer.Ordinal);
        diff.FoldersRemoved.Sort(StringComparer.Ordinal);
        diff.FoldersRenamed.Sort((a, b) => string.CompareOrdinal(a.OldPath, b.OldPath));
        diff.FoldersMoved.Sort((a, b) => string.CompareOrdinal(a.OldPath, b.OldPath));
        return diff;
    }

    private static void DiffFolders(ImportManifest previous, ImportManifest current, ImportDiff diff)
    {
        var prevFolders = previous.Folders
            .Where(f => !string.IsNullOrEmpty(f.Key))
            .GroupBy(f => f.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var curFolders = current.Folders
            .Where(f => !string.IsNullOrEmpty(f.Key))
            .GroupBy(f => f.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var prevUrls = BuildFolderUrlSets(previous);
        var curUrls = BuildFolderUrlSets(current);

        var removedKeys = prevFolders.Keys
            .Where(k => !curFolders.ContainsKey(k))
            .OrderBy(k => KeyDepth(k))
            .ThenBy(k => k, StringComparer.Ordinal)
            .ToList();
        var addedKeys = curFolders.Keys
            .Where(k => !prevFolders.ContainsKey(k))
            .OrderBy(k => KeyDepth(k))
            .ThenBy(k => k, StringComparer.Ordinal)
            .ToList();

        var paired = new Dictionary<string, string>(StringComparer.Ordinal);
        var usedAdded = new HashSet<string>(StringComparer.Ordinal);

        foreach (var oldKey in removedKeys)
        {
            var oldParent = ParentKey(oldKey);
            var oldLeaf = LeafKey(oldKey);

            // A folder under an already-paired renamed/moved ancestor follows it automatically
            // when its own leaf name and relative position are unchanged.
            if (paired.TryGetValue(oldParent, out var mappedParent))
            {
                var implied = addedKeys.FirstOrDefault(newKey =>
                    !usedAdded.Contains(newKey) &&
                    string.Equals(ParentKey(newKey), mappedParent, StringComparison.Ordinal) &&
                    string.Equals(LeafKey(newKey), oldLeaf, StringComparison.Ordinal));
                if (implied is not null)
                {
                    usedAdded.Add(implied);
                    paired[oldKey] = implied;
                    continue;
                }
            }

            string? bestNewKey = null;
            var bestScore = double.MinValue;
            foreach (var newKey in addedKeys)
            {
                if (usedAdded.Contains(newKey))
                    continue;

                var newParent = ParentKey(newKey);
                var newLeaf = LeafKey(newKey);
                var sameLeaf = string.Equals(newLeaf, oldLeaf, StringComparison.Ordinal);
                var parentsEquivalent = string.Equals(newParent, oldParent, StringComparison.Ordinal) ||
                                        (paired.TryGetValue(oldParent, out var mapped) &&
                                         string.Equals(newParent, mapped, StringComparison.Ordinal));

                var oldSet = prevUrls[oldKey];
                var newSet = curUrls[newKey];
                var equalContent = oldSet.Count > 0 && oldSet.SetEquals(newSet);
                var similarity = Jaccard(oldSet, newSet);

                // Evidence required to pair two paths: same leaf name, equal non-empty content,
                // or similar content under the same/equivalent parent.
                if (!sameLeaf && !equalContent && !(parentsEquivalent && similarity >= 0.6))
                    continue;

                var score = 0d;
                if (sameLeaf) score += 2;
                if (parentsEquivalent) score += 2;
                if (equalContent) score += 3;
                score += similarity * 2;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestNewKey = newKey;
                }
            }

            if (bestNewKey is null)
                continue;

            usedAdded.Add(bestNewKey);
            paired[oldKey] = bestNewKey;
            var renamed = !string.Equals(LeafKey(bestNewKey), oldLeaf, StringComparison.Ordinal);
            var newParentKey = ParentKey(bestNewKey);
            var moved = !string.Equals(newParentKey, oldParent, StringComparison.Ordinal) &&
                        !(paired.TryGetValue(oldParent, out var mappedParentKey) &&
                          string.Equals(newParentKey, mappedParentKey, StringComparison.Ordinal));

            if (!renamed && !moved)
                continue;

            var change = new ImportFolderChange
            {
                OldPath = prevFolders[oldKey].Path,
                NewPath = curFolders[bestNewKey].Path,
            };
            if (renamed)
                diff.FoldersRenamed.Add(change);
            else
                diff.FoldersMoved.Add(change);
        }

        foreach (var key in removedKeys)
        {
            if (!paired.ContainsKey(key))
                diff.FoldersRemoved.Add(prevFolders[key].Path);
        }

        foreach (var key in addedKeys)
        {
            if (!usedAdded.Contains(key))
                diff.FoldersAdded.Add(curFolders[key].Path);
        }
    }

    private static Dictionary<string, HashSet<string>> BuildFolderUrlSets(ImportManifest manifest)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var folder in manifest.Folders)
        {
            if (!string.IsNullOrEmpty(folder.Key))
                result[folder.Key] = new HashSet<string>(StringComparer.Ordinal);
        }

        foreach (var bookmark in manifest.Bookmarks)
        {
            if (string.IsNullOrEmpty(bookmark.FolderKey))
                continue;
            var key = bookmark.FolderKey;
            while (key.Length > 0)
            {
                if (result.TryGetValue(key, out var set))
                    set.Add(bookmark.Url);
                key = ParentKey(key);
            }
        }

        return result;
    }

    private static double Jaccard(HashSet<string> left, HashSet<string> right)
    {
        if (left.Count == 0 && right.Count == 0)
            return 0;
        var intersection = 0;
        foreach (var item in left)
        {
            if (right.Contains(item))
                intersection++;
        }
        var union = left.Count + right.Count - intersection;
        return union == 0 ? 0 : (double)intersection / union;
    }

    private static int KeyDepth(string key) => key.Split(KeySeparator).Length;

    private static string ParentKey(string key)
    {
        var index = key.LastIndexOf(KeySeparator, StringComparison.Ordinal);
        return index < 0 ? string.Empty : key[..index];
    }

    private static string LeafKey(string key)
    {
        var index = key.LastIndexOf(KeySeparator, StringComparison.Ordinal);
        return index < 0 ? key : key[(index + 1)..];
    }

    /// <summary>
    /// Finds the previously tracked source that represents the same bookmark collection: first by
    /// browser + file name, then by content overlap so renamed export files are still recognised.
    /// </summary>
    public static ImportSourceEntity? FindMatchingSource(
        IReadOnlyList<ImportSourceEntity> sources,
        ImportSourceDescriptor descriptor,
        ImportManifest manifest)
    {
        var browser = (descriptor.Browser ?? string.Empty).Trim();
        var fileName = (string.IsNullOrWhiteSpace(descriptor.FileName)
            ? Path.GetFileName(descriptor.FilePath ?? string.Empty)
            : descriptor.FileName).Trim();
        var candidates = sources
            .Where(s => string.Equals(s.Browser, browser, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count == 0)
            return null;

        var exact = candidates
            .Where(s => string.Equals(s.Name, fileName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.LastImportedAtUtc)
            .FirstOrDefault();
        if (exact is not null)
            return exact;

        if (manifest.Bookmarks.Count == 0)
            return null;

        var currentUrls = manifest.Bookmarks.Select(b => b.Url).ToHashSet(StringComparer.Ordinal);
        ImportSourceEntity? best = null;
        var bestRatio = 0d;
        var bestTime = default(DateTime);
        foreach (var candidate in candidates)
        {
            var previous = DeserializeManifest(candidate.LastManifestJson);
            if (previous.Bookmarks.Count == 0)
                continue;
            var previousUrls = previous.Bookmarks.Select(b => b.Url).ToHashSet(StringComparer.Ordinal);
            var min = Math.Min(previousUrls.Count, currentUrls.Count);
            if (min == 0)
                continue;
            var intersection = currentUrls.Count(previousUrls.Contains);
            var ratio = (double)intersection / min;
            if (ratio >= 0.5 &&
                (ratio > bestRatio || (Math.Abs(ratio - bestRatio) < 1e-9 && candidate.LastImportedAtUtc > bestTime)))
            {
                best = candidate;
                bestRatio = ratio;
                bestTime = candidate.LastImportedAtUtc;
            }
        }

        return best;
    }

    /// <summary>
    /// Removes folder nodes that already existed in the previous manifest and have no new
    /// descendant, so a repeat import does not resurrect folders the user deleted locally.
    /// </summary>
    public static List<BookmarkFolder> PruneFolders(IReadOnlyList<BookmarkFolder> nodes, HashSet<string> previousFolderKeys)
        => PruneFolders(nodes, [], previousFolderKeys);

    private static List<BookmarkFolder> PruneFolders(
        IReadOnlyList<BookmarkFolder> nodes,
        List<string> parentSegments,
        HashSet<string> previousFolderKeys)
    {
        var result = new List<BookmarkFolder>();
        foreach (var node in nodes)
        {
            var name = node.Name.Trim();
            if (name.Length == 0)
            {
                result.AddRange(PruneFolders(node.Children, parentSegments, previousFolderKeys));
                continue;
            }

            var segments = new List<string>(parentSegments) { name };
            var key = FolderPaths.ToKey(segments);
            if (!previousFolderKeys.Contains(key))
            {
                // Everything below a brand-new folder is new as well.
                result.Add(new BookmarkFolder
                {
                    Name = node.Name,
                    SortOrder = node.SortOrder,
                    Children = node.Children,
                });
                continue;
            }

            var children = PruneFolders(node.Children, segments, previousFolderKeys);
            if (children.Count > 0)
            {
                result.Add(new BookmarkFolder
                {
                    Name = node.Name,
                    SortOrder = node.SortOrder,
                    Children = children,
                });
            }
        }

        return result;
    }
}
