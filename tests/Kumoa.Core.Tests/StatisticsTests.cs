using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class StatisticsTests
{
    [Fact]
    public async Task GetLibraryStatsAsync_AggregatesCountsAndTopLists()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var tree = new[]
        {
            new BookmarkFolder { Name = "Dev", SortOrder = 0 },
            new BookmarkFolder { Name = "Reading", SortOrder = 1 },
        };
        await repo.ImportAsync(
        [
            new BookmarkEntry { Url = "https://a.example.com/1", Title = "A1", FolderPath = "Dev", Tags = ["dotnet", "tools"] },
            new BookmarkEntry { Url = "https://a.example.com/2", Title = "A2", FolderPath = "Dev", Tags = ["dotnet"] },
            new BookmarkEntry { Url = "https://b.example.org/1", Title = "B1", FolderPath = "Reading", Tags = ["news"] },
            new BookmarkEntry { Url = "https://c.example.net/1", Title = "C1", FolderPath = "Reading" },
            new BookmarkEntry { Url = "https://d.example.io/1", Title = "D1", FolderPath = "Reading" },
            new BookmarkEntry { Url = "https://e.example.io/1", Title = "E1", FolderPath = "Reading" },
        ], tree);

        var links = await repo.GetLinksAsync();
        var a1 = links.Single(l => l.Title == "A1");
        var a2 = links.Single(l => l.Title == "A2");
        var b1 = links.Single(l => l.Title == "B1");
        var c1 = links.Single(l => l.Title == "C1");
        var d1 = links.Single(l => l.Title == "D1");
        var e1 = links.Single(l => l.Title == "E1");

        await repo.UpdateAnalysisSuccessAsync(a1.Id, "s", "Tools", ["dotnet", "cli"], "P", "M");
        await repo.UpdateAnalysisSuccessAsync(a2.Id, "s", "Tools", ["dotnet"], "P", "M");
        await repo.UpdateAnalysisSuccessAsync(b1.Id, "s", "News", ["news"], "P", "M");
        await repo.SetAnalysisStateAsync(c1.Id, AnalysisStatus.Failed, "boom");
        await repo.SetFavoriteAsync(a1.Id, true);
        await repo.SetArchivedAsync(d1.Id, true);
        await repo.UpdateLinkCheckAsync(b1.Id, LinkHealthStatus.Broken, 404, "HTTP 404", DateTimeOffset.UtcNow);
        await repo.DeleteLinksAsync([e1.Id]);
        var gone = await repo.AddFolderAsync(null, "Gone");
        await repo.DeleteFolderAsync(gone.Id);

        var stats = await repo.GetLibraryStatsAsync(topCount: 3);

        // Active non-archived: A1, A2, B1, C1 (D1 archived, E1 in trash).
        Assert.Equal(4, stats.TotalLinks);
        Assert.Equal(1, stats.ArchivedLinks);
        Assert.Equal(1, stats.FavoriteLinks);
        Assert.Equal(3, stats.AnalyzedLinks);
        Assert.Equal(0, stats.PendingLinks);
        Assert.Equal(1, stats.FailedLinks);
        Assert.Equal(0, stats.GitHubLinks);
        Assert.Equal(1, stats.BrokenLinks);
        Assert.Equal(1, stats.TrashLinks);
        Assert.Equal(1, stats.TrashFolders);
        Assert.Equal(2, stats.FolderCount); // Dev, Reading
        Assert.Equal(4, stats.TagCount); // dotnet, tools, cli, news
        Assert.Equal(2, stats.CategoryCount); // Tools, News
        Assert.Equal("Tools", stats.TopCategories[0].Name);
        Assert.Equal(2, stats.TopCategories[0].Count);
        Assert.Equal("a.example.com", stats.TopDomains[0].Name);
        Assert.Equal(2, stats.TopDomains[0].Count);
        Assert.Equal("dotnet", stats.TopTags[0].Name);
        Assert.Equal(2, stats.TopTags[0].Count);
    }
}
