using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class ManualSortTests
{
    private static List<LinkRecord> SortedManually(IEnumerable<LinkRecord> links)
        => links.OrderBy(l => l.ManualOrder ?? l.SortOrder).ThenBy(l => l.SortOrder).ToList();

    [Fact]
    public async Task ReorderLinks_ReordersVisibleSubsetAndKeepsOtherLinksInPlace()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        await repo.ImportAsync(
        [
            new BookmarkEntry { Url = "https://example.com/a", Title = "A" },
            new BookmarkEntry { Url = "https://example.com/b", Title = "B" },
            new BookmarkEntry { Url = "https://example.com/c", Title = "C" },
            new BookmarkEntry { Url = "https://example.com/d", Title = "D" },
        ]);

        var initial = SortedManually(await repo.GetLinksAsync());
        Assert.Equal(["A", "B", "C", "D"], initial.Select(l => l.Title));

        // Reorder a filtered subset [A, C] into [C, A]: they swap their global slots, B and D stay put.
        var a = initial[0];
        var c = initial[2];
        Assert.True(await repo.ReorderLinksAsync([c.Id, a.Id]));

        var links = await repo.GetLinksAsync();
        var reordered = SortedManually(links);
        Assert.Equal(["C", "B", "A", "D"], reordered.Select(l => l.Title));
        Assert.Equal([0, 1, 2, 3], reordered.Select(l => l.ManualOrder ?? -1));
        // Original import order is untouched.
        Assert.Equal(["A", "B", "C", "D"], links.OrderBy(l => l.SortOrder).Select(l => l.Title));
        Assert.Equal(c.Id, links.Single(l => l.Title == "C").Clone().Id);

        // Undo by reordering the same subset back.
        Assert.True(await repo.ReorderLinksAsync([a.Id, c.Id]));
        Assert.Equal(["A", "B", "C", "D"], SortedManually(await repo.GetLinksAsync()).Select(l => l.Title));

        // Unknown ids make the call a no-op.
        Assert.False(await repo.ReorderLinksAsync(["missing", a.Id]));
        Assert.Equal(["A", "B", "C", "D"], SortedManually(await repo.GetLinksAsync()).Select(l => l.Title));
    }

    [Fact]
    public async Task NewlyImportedLinks_AppendAfterManualOrder()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        await repo.ImportAsync(
        [
            new BookmarkEntry { Url = "https://example.com/a", Title = "A" },
            new BookmarkEntry { Url = "https://example.com/b", Title = "B" },
        ]);
        var links = await repo.GetLinksAsync();
        var b = links.Single(l => l.Title == "B");
        var a = links.Single(l => l.Title == "A");
        await repo.ReorderLinksAsync([b.Id, a.Id]);

        await repo.ImportAsync([new BookmarkEntry { Url = "https://example.com/new", Title = "New" }]);
        var sorted = SortedManually(await repo.GetLinksAsync());
        Assert.Equal(["B", "A", "New"], sorted.Select(l => l.Title));
        Assert.Null(sorted[2].ManualOrder); // new links fall back to their ever-increasing import order
    }
}
