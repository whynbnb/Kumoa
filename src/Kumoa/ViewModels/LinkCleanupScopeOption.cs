using Kumoa.Core.Models;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>Selectable cleanup scope row mirroring the sidebar categories and folders.</summary>
public sealed record LinkCleanupScopeOption(
    LinkCleanupScope Scope,
    string Key,
    string Name,
    string DisplayText,
    string Tooltip);

/// <summary>Builds localized cleanup scope options with counts from the current library.</summary>
public static class LinkCleanupScopeCatalog
{
    public static IReadOnlyList<LinkCleanupScopeOption> Build(
        LocalizationService loc,
        IReadOnlyList<LinkRecord> links,
        IReadOnlyList<FolderRecord> folders)
    {
        var options = new List<LinkCleanupScopeOption>();
        var active = links.Where(l => !l.IsArchived).ToList();

        void Add(LinkCleanupScope scope, string key, string name, int count, string? tooltip = null)
        {
            options.Add(new LinkCleanupScopeOption(
                scope,
                key,
                name,
                loc.Format("LinkCleanupScopeOptionFormat", name, count),
                tooltip ?? name));
        }

        Add(LinkCleanupScopes.All, "all", loc.Get("NavAll"), active.Count);
        Add(LinkCleanupScopes.Pending, "pending", loc.Get("NavPending"),
            active.Count(l => l.AnalysisStatus is AnalysisStatus.New or AnalysisStatus.Failed));
        Add(LinkCleanupScopes.Favorites, "favorites", loc.Get("NavFavorites"), active.Count(l => l.IsFavorite));
        Add(LinkCleanupScopes.GitHub, "github", loc.Get("NavGitHub"), active.Count(l => l.IsGitHub));
        Add(LinkCleanupScopes.Broken, "broken", loc.Get("NavBroken"),
            active.Count(l => l.LinkHealth == LinkHealthStatus.Broken));
        Add(LinkCleanupScopes.Archived, "archived", loc.Get("NavArchived"), links.Count(l => l.IsArchived));

        var children = folders
            .GroupBy(f => string.IsNullOrEmpty(f.ParentId) ? string.Empty : f.ParentId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                StringComparer.Ordinal);
        var directCounts = active
            .Where(l => !string.IsNullOrEmpty(l.FolderId))
            .GroupBy(l => l.FolderId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var subtreeCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        int CountFor(string folderId)
        {
            if (subtreeCounts.TryGetValue(folderId, out var cached))
                return cached;
            var total = directCounts.GetValueOrDefault(folderId);
            if (children.TryGetValue(folderId, out var nested))
            {
                foreach (var child in nested)
                    total += CountFor(child.Id);
            }
            subtreeCounts[folderId] = total;
            return total;
        }

        void AppendFolders(string parentId)
        {
            if (!children.TryGetValue(parentId, out var nested))
                return;
            foreach (var folder in nested)
            {
                var path = string.IsNullOrWhiteSpace(folder.Path) ? folder.Name : folder.Path;
                var name = loc.Format("LinkCleanupScopeFolderNameFormat", path);
                Add(LinkCleanupScopes.Folder(folder.Id), "folder:" + folder.Id, name, CountFor(folder.Id), path);
                AppendFolders(folder.Id);
            }
        }
        AppendFolders(string.Empty);

        var unfiled = active.Count(l => string.IsNullOrEmpty(l.FolderId));
        if (unfiled > 0)
            Add(LinkCleanupScopes.Unfiled, "unfiled", loc.Get("LinkCleanupScopeUnfiled"), unfiled);

        return options;
    }
}
