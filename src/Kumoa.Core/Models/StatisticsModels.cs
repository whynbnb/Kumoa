namespace Kumoa.Core.Models;

/// <summary>A name with its occurrence count, used by the library overview.</summary>
public sealed record CountedName(string Name, int Count);

/// <summary>Aggregate library statistics for the overview dashboard.</summary>
public sealed record LibraryStats(
    int TotalLinks,
    int ArchivedLinks,
    int FavoriteLinks,
    int AnalyzedLinks,
    int PendingLinks,
    int FailedLinks,
    int GitHubLinks,
    int BrokenLinks,
    int TrashLinks,
    int TrashFolders,
    int FolderCount,
    int TagCount,
    int CategoryCount,
    IReadOnlyList<CountedName> TopCategories,
    IReadOnlyList<CountedName> TopDomains,
    IReadOnlyList<CountedName> TopTags);
