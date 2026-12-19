using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class BatchOperationsTests
{
    [Fact]
    public async Task MoveLinks_MovesToFolderAndBackToUnfiled()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        await repo.ImportAsync(
        [
            new BookmarkEntry { Url = "https://example.com/a", Title = "A", FolderPath = "Reading" },
            new BookmarkEntry { Url = "https://example.com/b", Title = "B", FolderPath = "Reading" },
            new BookmarkEntry { Url = "https://example.com/c", Title = "C", FolderPath = "Dev" },
        ]);

        var links = await repo.GetLinksAsync();
        var a = links.Single(l => l.Title == "A");
        var b = links.Single(l => l.Title == "B");
        var target = await repo.AddFolderAsync(null, "Archive");

        var moved = await repo.MoveLinksAsync([a.Id, b.Id], target.Id);
        Assert.Equal(2, moved);
        var updated = await repo.GetLinksAsync();
        Assert.Equal("Archive", updated.Single(l => l.Id == a.Id).FolderPath);
        Assert.Equal(target.Id, updated.Single(l => l.Id == a.Id).FolderId);
        Assert.Equal("Dev", updated.Single(l => l.Title == "C").FolderPath);

        var movedToRoot = await repo.MoveLinksAsync([a.Id], null);
        Assert.Equal(1, movedToRoot);
        var rootLink = (await repo.GetLinksAsync()).Single(l => l.Id == a.Id);
        Assert.Equal(string.Empty, rootLink.FolderId);
        Assert.Equal(string.Empty, rootLink.FolderPath);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.MoveLinksAsync([b.Id], "missing-folder"));
    }

    [Fact]
    public async Task AddAndRemoveTags_UpdatesOnlyTargetLinks_AndPreservesOtherSources()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var a = LinkFactory.CreateManual("https://example.com/a", "A", "", "", ["manual-a"]);
        var b = LinkFactory.CreateManual("https://example.com/b", "B", "", "", []);
        var c = LinkFactory.CreateManual("https://example.com/c", "C", "", "", []);
        await repo.AddLinkAsync(a, a.Tags);
        await repo.AddLinkAsync(b, b.Tags);
        await repo.AddLinkAsync(c, c.Tags);

        await repo.UpdateAnalysisSuccessAsync(a.Id, "summary", "Dev", ["llm-tag"], "P", "M");
        await repo.UpdateAnalysisSuccessAsync(b.Id, "summary", "Dev", ["shared", "llm-tag"], "P", "M");

        // Adding tags ignores blanks/duplicates and only applies to active selections.
        var added = await repo.AddTagsToLinksAsync([a.Id, b.Id, "missing"], ["  #New Tag ", "new-tag", "", "shared"]);
        Assert.Equal(2, added);
        var afterAdd = await repo.GetLinksAsync();
        var linkA = afterAdd.Single(l => l.Id == a.Id);
        var linkB = afterAdd.Single(l => l.Id == b.Id);
        Assert.Contains("New-Tag", linkA.Tags);
        Assert.Contains("shared", linkB.Tags);
        Assert.DoesNotContain("New-Tag", afterAdd.Single(l => l.Id == c.Id).Tags);

        // Adding the same manual tags again is idempotent.
        await repo.AddTagsToLinksAsync([a.Id], ["New-Tag"]);
        var manualRows = repo.Orm.Select<LinkTagEntity>()
            .Where(lt => lt.LinkId == a.Id && lt.Source == TagSources.Manual)
            .ToList();
        Assert.Equal(3, manualRows.Count); // manual-a, New-Tag, shared

        // Removing a tag removes it from all sources on the selected links only.
        var removed = await repo.RemoveTagsFromLinksAsync([a.Id], ["llm-tag"]);
        Assert.Equal(1, removed);
        var afterRemove = await repo.GetLinksAsync();
        Assert.DoesNotContain("llm-tag", afterRemove.Single(l => l.Id == a.Id).Tags);
        Assert.Contains("llm-tag", afterRemove.Single(l => l.Id == b.Id).Tags);
        Assert.Contains("manual-a", afterRemove.Single(l => l.Id == a.Id).Tags);

        var none = await repo.RemoveTagsFromLinksAsync([c.Id], ["llm-tag"]);
        Assert.Equal(0, none);
    }
}
