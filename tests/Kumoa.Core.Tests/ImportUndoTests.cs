using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class ImportUndoTests
{
    private static BookmarkFolder Folder(string name, params BookmarkFolder[] children)
        => new() { Name = name, SortOrder = 0, Children = [.. children] };

    private static BookmarkEntry Entry(string url, string title, params string[] segments) => new()
    {
        Url = url,
        Title = title,
        FolderPath = string.Join(" / ", segments),
        FolderSegments = [.. segments],
        SourceBrowser = "Chromium",
        SourceFile = "bookmarks.html",
        Tags = ["imported"],
    };

    private static ImportSourceDescriptor Source => new()
    {
        Browser = "Chromium", FileName = "bookmarks.html", FilePath = "/tmp/bookmarks.html", Format = "HTML",
    };

    [Fact]
    public async Task UndoImportRun_MovesAddedLinksAndEmptyFoldersToTrash_AndRestoresManifest()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var folders = new[] { Folder("Dev", Folder("Sub")), Folder("Empty") };
        var entries = new[]
        {
            Entry("https://example.com/a", "A", "Dev"),
            Entry("https://example.com/b", "B", "Dev", "Sub"),
            Entry("https://example.com/c", "C"),
        };
        var first = await repo.ImportFileAsync(entries, folders, Source);
        Assert.Equal(3, first.Added);
        var links = await repo.GetLinksAsync();
        Assert.All(links, l => Assert.Equal(first.RunId, l.ImportRunId));

        var result = await repo.UndoImportRunAsync(first.RunId);
        Assert.False(result.AlreadyUndone);
        Assert.Equal(3, result.LinksRemoved);
        Assert.True(result.FoldersRemoved >= 3); // Dev, Dev/Sub, Empty
        Assert.True(result.SourceManifestRestored);

        Assert.Empty(await repo.GetLinksAsync());
        Assert.Equal(3, (await repo.GetDeletedLinksAsync()).Count);
        Assert.All(await repo.GetDeletedLinksAsync(), l => Assert.Contains("imported", l.Tags));
        Assert.Empty(await repo.GetFoldersAsync());
        Assert.True((await repo.GetDeletedFoldersAsync()).Count >= 3);

        var run = Assert.Single(await repo.GetImportRunsAsync());
        Assert.NotNull(run.UndoneAtUtc);
        Assert.True(run.IsUndone);

        // Undoing again is a no-op.
        var again = await repo.UndoImportRunAsync(first.RunId);
        Assert.True(again.AlreadyUndone);
        Assert.Equal(0, again.LinksRemoved);

        // The manifest was rolled back, so importing the same file again brings every link back.
        var second = await repo.ImportFileAsync(entries, folders, Source);
        Assert.Equal(3, second.Added);
        Assert.Equal(3, (await repo.GetLinksAsync()).Count);
        var runs = await repo.GetImportRunsAsync();
        Assert.Equal(2, runs.Count);
        Assert.Null(runs.Single(r => r.Id == second.RunId).UndoneAtUtc);
    }

    [Fact]
    public async Task UndoImportRun_KeepsFoldersStillUsedByOtherLinks_AndOnlyRollsBackLatestManifest()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var foldersV1 = new[] { Folder("Dev") };
        var entriesV1 = new[] { Entry("https://example.com/a", "A", "Dev") };
        var first = await repo.ImportFileAsync(entriesV1, foldersV1, Source);
        Assert.Equal(1, first.Added);

        var foldersV2 = new[] { Folder("Dev", Folder("New")), Folder("Fresh") };
        var entriesV2 = entriesV1.Concat(new[]
        {
            Entry("https://example.com/new1", "New1", "Dev", "New"),
            Entry("https://example.com/new2", "New2", "Fresh"),
        }).ToArray();
        var second = await repo.ImportFileAsync(entriesV2, foldersV2, Source);
        Assert.True(second.IsRecognizedSource);
        Assert.Equal(2, second.Added);
        Assert.Equal(2, second.FoldersAdded);

        // Undo the second run: its two new links and two new empty folders go away, Dev stays.
        var undoSecond = await repo.UndoImportRunAsync(second.RunId);
        Assert.Equal(2, undoSecond.LinksRemoved);
        Assert.Equal(2, undoSecond.FoldersRemoved);
        Assert.True(undoSecond.SourceManifestRestored);

        var remaining = await repo.GetLinksAsync();
        var onlyV1 = Assert.Single(remaining);
        Assert.Equal("A", onlyV1.Title);
        var activeFolders = await repo.GetFoldersAsync();
        Assert.Equal(["Dev"], activeFolders.Select(f => f.Path));

        // Re-importing v2 adds the two links again because the manifest went back to v1.
        var third = await repo.ImportFileAsync(entriesV2, foldersV2, Source);
        Assert.Equal(2, third.Added);
        Assert.Equal(2, third.FoldersAdded);

        // Undoing the older first run while a newer active run exists removes only its own link
        // and does not touch the collection manifest.
        var undoFirst = await repo.UndoImportRunAsync(first.RunId);
        Assert.Equal(1, undoFirst.LinksRemoved);
        Assert.Equal(0, undoFirst.FoldersRemoved); // Dev still contains the newer links
        Assert.False(undoFirst.SourceManifestRestored);
        Assert.Equal(["New1", "New2"], (await repo.GetLinksAsync()).Select(l => l.Title).OrderBy(t => t));

        // Folders created by the newer run stay because its links still live in them.
        Assert.Contains(await repo.GetFoldersAsync(), f => f.Path == "Dev");
        Assert.Contains(await repo.GetFoldersAsync(), f => f.Path == "Dev / New");
        Assert.Contains(await repo.GetFoldersAsync(), f => f.Path == "Fresh");
    }
}
