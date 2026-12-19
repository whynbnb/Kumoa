using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class DatabasePolicyTests
{
    private static BookmarkFolder Folder(string name, int order, params BookmarkFolder[] children)
        => new() { Name = name, SortOrder = order, Children = [.. children] };

    private static BookmarkEntry Entry(string url, string title, string[] segments, params string[] tags) => new()
    {
        Url = url,
        Title = title,
        FolderPath = string.Join(" / ", segments),
        FolderSegments = [.. segments],
        SourceBrowser = "Chromium",
        SourceFile = "bookmarks.html",
        Tags = [.. tags],
    };

    [Fact]
    public async Task SoftDelete_Aop_InterceptsFreeSqlDeletes_AndTrashRestorePurgeWork()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        BookmarkFolder[] tree =
        [
            Folder("Dev", 0, Folder("Sub", 0)),
            Folder("Reading", 1),
        ];
        BookmarkEntry[] entries =
        [
            Entry("https://example.com/a", "Alpha", ["Dev"], "t1"),
            Entry("https://example.com/b", "Beta", ["Dev", "Sub"], "t2"),
            Entry("https://example.com/c", "Gamma", ["Reading"], "t3"),
        ];
        await repo.ImportAsync(entries, tree);

        var links = await repo.GetLinksAsync();
        var a = links.Single(l => l.Url == "https://example.com/a");
        var b = links.Single(l => l.Url == "https://example.com/b");
        var c = links.Single(l => l.Url == "https://example.com/c");

        // Archive is independent from delete: the link stays in the library.
        await repo.SetArchivedAsync(a.Id, true);
        var archived = await repo.GetLinkAsync(a.Id);
        Assert.NotNull(archived);
        Assert.True(archived!.IsArchived);
        Assert.NotNull(archived.ArchivedAtUtc);
        Assert.Contains(await repo.GetLinksAsync(), l => l.Id == a.Id);
        await repo.SetArchivedAsync(a.Id, false);
        var unarchived = await repo.GetLinkAsync(a.Id);
        Assert.False(unarchived!.IsArchived);
        Assert.Null(unarchived.ArchivedAtUtc);

        // Deleting through FreeSql directly is intercepted by the AOP interceptor.
        repo.Orm.Delete<LinkEntity>().Where(l => l.Id == a.Id).ExecuteAffrows();

        Assert.DoesNotContain(await repo.GetLinksAsync(), l => l.Id == a.Id);
        Assert.Null(await repo.GetLinkAsync(a.Id));
        var deletedEntity = repo.Orm.Select<LinkEntity>()
            .DisableGlobalFilter("soft_delete")
            .Where(l => l.Id == a.Id)
            .First();
        Assert.NotNull(deletedEntity);
        Assert.True(deletedEntity.IsDeleted);
        Assert.NotNull(deletedEntity.DeletedAtUtc);
        Assert.False(string.IsNullOrEmpty(deletedEntity.DeletedBatchId));
        Assert.Null(deletedEntity.ActiveUrlKey);
        Assert.Equal("Alpha", deletedEntity.Title); // row content untouched

        // The trash exposes the row with its tags preserved.
        var trashed = Assert.Single(await repo.GetDeletedLinksAsync(), l => l.Id == a.Id);
        Assert.True(trashed.IsDeleted);
        Assert.NotNull(trashed.DeletedAtUtc);
        Assert.Equal("Alpha", trashed.Title);
        Assert.Contains("t1", trashed.Tags);

        // The unique index only covers active rows, so the same URL can be added again.
        var again = LinkFactory.CreateManual("https://example.com/a", "Alpha again", "", "", []);
        Assert.True(await repo.AddLinkAsync(again, []));

        // Restoring a link whose URL conflicts with an active link is skipped.
        var conflict = await repo.RestoreLinksAsync([a.Id]);
        Assert.Equal(0, conflict.Restored);
        Assert.Equal(1, conflict.Skipped);

        // Permanently purging the new active link (after soft delete) leaves only the original in trash.
        await repo.DeleteLinksAsync([again.Id]);
        Assert.True(await repo.PurgeLinkAsync(again.Id));
        Assert.Null(repo.Orm.Select<LinkEntity>().DisableGlobalFilter("soft_delete").Where(l => l.Id == again.Id).First());

        // Restoring the original recovers its tags and metadata.
        var restored = await repo.RestoreLinksAsync([a.Id]);
        Assert.Equal(1, restored.Restored);
        Assert.Equal(0, restored.Skipped);
        var recovered = await repo.GetLinkAsync(a.Id);
        Assert.NotNull(recovered);
        Assert.False(recovered!.IsDeleted);
        Assert.Null(recovered.DeletedAtUtc);
        Assert.Contains("t1", recovered.Tags);

        // Deleting a folder soft-deletes its subtree and links as one batch.
        var folders = await repo.GetFoldersAsync();
        var dev = folders.Single(f => f.Path == "Dev");
        var deleted = await repo.DeleteFolderAsync(dev.Id);
        Assert.Equal(2, deleted.FoldersDeleted);
        Assert.Equal(2, deleted.LinksDeleted); // a (restored into Dev) and b
        Assert.DoesNotContain(await repo.GetFoldersAsync(), f => f.Path.StartsWith("Dev"));
        Assert.DoesNotContain(await repo.GetLinksAsync(), l => l.Id == a.Id || l.Id == b.Id);
        Assert.Equal(2, (await repo.GetDeletedFoldersAsync()).Count);
        Assert.Contains(await repo.GetDeletedLinksAsync(), l => l.Id == b.Id && l.Tags.Contains("t2"));

        // Restoring the folder brings back the whole subtree and links deleted with it.
        var restoredFolder = await repo.RestoreFolderAsync(dev.Id);
        Assert.Equal(2, restoredFolder.FoldersRestored);
        Assert.Equal(2, restoredFolder.LinksRestored);
        Assert.Contains(await repo.GetFoldersAsync(), f => f.Path == "Dev / Sub");
        Assert.Contains(await repo.GetLinksAsync(), l => l.Id == b.Id);

        // Deleting a link separately before deleting its folder keeps it out of the folder's batch.
        await repo.DeleteLinksAsync([b.Id]);
        await repo.DeleteFolderAsync(dev.Id);
        var restoredWithoutB = await repo.RestoreFolderAsync(dev.Id);
        Assert.Equal(2, restoredWithoutB.FoldersRestored);
        Assert.Equal(1, restoredWithoutB.LinksRestored);
        Assert.Contains(await repo.GetDeletedLinksAsync(), l => l.Id == b.Id);

        // Purging a deleted folder physically removes its subtree and the deleted links inside it.
        await repo.DeleteFolderAsync(dev.Id);
        Assert.True(await repo.PurgeFolderAsync(dev.Id));
        var allFolders = repo.Orm.Select<FolderEntity>().DisableGlobalFilter("soft_delete").ToList();
        Assert.DoesNotContain(allFolders, f => f.Path.StartsWith("Dev"));
        var allLinks = repo.Orm.Select<LinkEntity>().DisableGlobalFilter("soft_delete").ToList();
        Assert.DoesNotContain(allLinks, l => l.Url is "https://example.com/a" or "https://example.com/b");

        // Compaction purges the remaining trash, removes orphan tags and vacuums the database.
        await repo.DeleteLinksAsync([c.Id]);
        var compact = await repo.CompactAsync();
        Assert.Equal(1, compact.LinksPurged);
        Assert.Equal(0, compact.FoldersPurged);
        Assert.Equal(3, compact.TagsPurged);
        Assert.Equal(0, repo.Orm.Select<LinkEntity>().DisableGlobalFilter("soft_delete").Count());
        Assert.Equal(0, repo.Orm.Select<FolderEntity>().DisableGlobalFilter("soft_delete").Where(f => f.IsDeleted).Count());
        Assert.Single(await repo.GetFoldersAsync()); // the active Reading folder stays
        Assert.DoesNotContain(repo.Orm.Select<TagEntity>().ToList(), t => t.Name is "t1" or "t2" or "t3");
        Assert.True(compact.SizeAfterBytes >= 0);
    }

    [Fact]
    public async Task SoftDelete_FolderPathCanBeReused_ButRestoringConflictIsRejected()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var first = await repo.AddFolderAsync(null, "Inbox");
        await repo.DeleteFolderAsync(first.Id);
        Assert.Empty(await repo.GetFoldersAsync());
        Assert.Single(await repo.GetDeletedFoldersAsync());

        var second = await repo.AddFolderAsync(null, "Inbox");
        Assert.NotEqual(first.Id, second.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RestoreFolderAsync(first.Id));
        var listed = await repo.GetFoldersAsync();
        Assert.Equal(second.Id, Assert.Single(listed).Id);
    }
}
