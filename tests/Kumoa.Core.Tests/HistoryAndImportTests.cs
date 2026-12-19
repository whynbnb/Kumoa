using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class HistoryAndImportTests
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

    private static ImportSourceDescriptor Source(string fileName = "bookmarks.html") => new()
    {
        Browser = "Chromium",
        FileName = fileName,
        FilePath = "/exports/" + fileName,
        Format = "html",
    };

    [Fact]
    public async Task AnalysisHistory_RecordsSuccessAndFailure_AndCanApplyPreviousResult()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://example.com/article", "Article", "", "", ["manual"]);
        await repo.AddLinkAsync(link, link.Tags);

        await repo.UpdateAnalysisSuccessAsync(link.Id, "Summary 1", "Cat1", ["t1", "t2"], "Provider 1", "model-1");
        await repo.UpdateAnalysisSuccessAsync(link.Id, "Summary 2", "Cat2", ["t3"], "Provider 2", "model-2");

        var history = await repo.GetAnalysisHistoryAsync(link.Id);
        Assert.Equal(2, history.Count);
        Assert.True(history[0].Succeeded);
        Assert.Equal("Summary 2", history[0].Summary);
        Assert.Equal("Cat2", history[0].Category);
        Assert.Equal("Provider 2", history[0].ProviderName);
        Assert.Equal("model-2", history[0].Model);
        Assert.Equal(["t3"], history[0].Tags);
        Assert.Equal("Summary 1", history[1].Summary);
        Assert.Equal(["t1", "t2"], history[1].Tags);

        await repo.SetAnalysisStateAsync(link.Id, AnalysisStatus.Failed, "boom");
        history = await repo.GetAnalysisHistoryAsync(link.Id);
        Assert.Equal(3, history.Count);
        Assert.False(history[0].Succeeded);
        Assert.Equal("boom", history[0].Error);
        Assert.True(history[0].CreatedAtUtc >= history[1].CreatedAtUtc);

        // Applying a previous successful result restores its fields and replaces only LLM tags.
        var first = history.Single(h => h.Summary == "Summary 1");
        Assert.True(await repo.ApplyAnalysisHistoryAsync(first.Id));
        var after = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(after);
        Assert.Equal("Summary 1", after!.Summary);
        Assert.Equal("Cat1", after.Category);
        Assert.Equal(AnalysisStatus.Done, after.AnalysisStatus);
        Assert.Equal(string.Empty, after.AnalysisError);
        Assert.Equal("Provider 1", after.AnalysisProviderName);
        Assert.Equal("model-1", after.AnalysisModel);
        Assert.Contains("manual", after.Tags);
        Assert.Contains("t1", after.Tags);
        Assert.DoesNotContain("t3", after.Tags);

        // Failed attempts cannot be applied, and applying does not append another history row.
        Assert.False(await repo.ApplyAnalysisHistoryAsync(history[0].Id));
        Assert.Equal(3, (await repo.GetAnalysisHistoryAsync(link.Id)).Count);
    }

    [Fact]
    public async Task PageSnapshots_AreRecordedInOrder_WithMetadata()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://example.com/page", "Page", "", "", []);
        await repo.AddLinkAsync(link, []);

        var firstId = await repo.AddPageSnapshotAsync(
            link.Id,
            link.Url,
            new PageMetadata("First title", "First description", "Site", "First excerpt"));
        var secondId = await repo.AddPageSnapshotAsync(
            link.Id,
            link.Url,
            new PageMetadata("Second title", "Second description", "Site", "Second excerpt"));

        Assert.True(firstId > 0);
        Assert.True(secondId > firstId);
        var snapshots = await repo.GetPageSnapshotsAsync(link.Id);
        Assert.Equal(2, snapshots.Count);
        Assert.Equal("Second title", snapshots[0].Title);
        Assert.Equal("Second description", snapshots[0].Description);
        Assert.Equal("Second excerpt", snapshots[0].Excerpt);
        Assert.Equal("Site", snapshots[0].SiteName);
        Assert.Equal(link.Url, snapshots[0].Url);
        Assert.Equal("First title", snapshots[1].Title);
    }

    [Fact]
    public async Task ImportTracking_RecognizesSameCollection_DiffsChanges_AndOnlyProcessesNewContent()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        BookmarkFolder[] firstTree =
        [
            Folder("Dev", 0, Folder("Sub", 0)),
            Folder("Old", 1),
        ];
        BookmarkEntry[] firstEntries =
        [
            Entry("https://example.com/a", "Alpha", ["Dev"]),
            Entry("https://example.com/b", "Beta", ["Dev", "Sub"]),
            Entry("https://example.com/c", "Gamma", ["Old"]),
            Entry("https://example.com/d", "Delta", ["Old"]),
        ];
        var first = await repo.ImportFileAsync(firstEntries, firstTree, Source());
        Assert.Equal(4, first.Total);
        Assert.Equal(4, first.Added);
        Assert.Equal(0, first.Skipped);
        Assert.Equal(3, first.FoldersAdded);
        Assert.False(first.IsRecognizedSource);
        Assert.NotEmpty(first.SourceId);
        Assert.NotNull(first.Diff);
        Assert.Equal(4, first.Diff!.Added.Count);
        Assert.Equal(3, first.Diff.FoldersAdded.Count);

        // Second export of the same collection: Dev renamed to Engineering, a bookmark added,
        // one removed, one moved, one renamed and a new empty folder appears.
        BookmarkFolder[] secondTree =
        [
            Folder("Engineering", 0, Folder("Sub", 0)),
            Folder("Reading", 1),
            Folder("NewFolder", 2),
        ];
        BookmarkEntry[] secondEntries =
        [
            Entry("https://example.com/a", "Alpha Renamed", ["Engineering"]),
            Entry("https://example.com/b", "Beta", ["Engineering", "Sub"]),
            Entry("https://example.com/c", "Gamma", ["Reading"]),
            Entry("https://example.com/e", "Epsilon", ["Reading"]),
        ];
        var second = await repo.ImportFileAsync(secondEntries, secondTree, Source());
        Assert.True(second.IsRecognizedSource);
        Assert.Equal(first.SourceId, second.SourceId);
        Assert.Equal(4, second.Total);
        Assert.Equal(1, second.Added);
        Assert.Equal(3, second.Skipped);
        var diff = second.Diff!;
        Assert.Equal(["https://example.com/e"], diff.Added.Select(x => x.Url));
        Assert.Equal(["https://example.com/d"], diff.Removed.Select(x => x.Url));
        Assert.Contains(diff.Moved, x => x.Url == "https://example.com/c" && x.OldFolderPath == "Old" && x.NewFolderPath == "Reading");
        Assert.Contains(diff.Moved, x => x.Url == "https://example.com/a" && x.OldFolderPath == "Dev" && x.NewFolderPath == "Engineering");
        Assert.Equal(["https://example.com/a"], diff.Renamed.Select(x => x.Url));
        Assert.Equal("Alpha", diff.Renamed[0].OldTitle);
        Assert.Equal("Alpha Renamed", diff.Renamed[0].Title);
        Assert.Contains(diff.FoldersRenamed, f => f.OldPath == "Dev" && f.NewPath == "Engineering");
        Assert.Contains("Old", diff.FoldersRemoved);
        Assert.Contains("Reading", diff.FoldersAdded);
        Assert.Contains("NewFolder", diff.FoldersAdded);
        Assert.DoesNotContain(diff.FoldersRenamed, f => f.OldPath == "Dev / Sub");

        // Only newly added content touches the library; existing links keep their old data.
        var active = await repo.GetLinksAsync();
        var a = active.Single(l => l.Url == "https://example.com/a");
        var b = active.Single(l => l.Url == "https://example.com/b");
        var c = active.Single(l => l.Url == "https://example.com/c");
        Assert.Equal("Alpha", a.Title);
        Assert.Equal("Dev", a.FolderPath);
        Assert.Equal("Dev / Sub", b.FolderPath);
        Assert.Equal("Old", c.FolderPath); // moved in the export but not rewritten in the library
        Assert.Contains(active, l => l.Url == "https://example.com/e");
        Assert.Contains(active, l => l.Url == "https://example.com/d");

        // A URL deleted locally is not resurrected by a re-import of the same collection.
        await repo.DeleteLinksAsync([c.Id]);
        var third = await repo.ImportFileAsync(secondEntries, secondTree, Source());
        Assert.True(third.IsRecognizedSource);
        Assert.Equal(0, third.Added);
        Assert.Equal(4, third.Skipped);
        Assert.Equal(0, third.FoldersAdded);
        Assert.False(third.Diff!.HasChanges);
        Assert.DoesNotContain(await repo.GetLinksAsync(), l => l.Url == "https://example.com/c");
        Assert.Contains(await repo.GetDeletedLinksAsync(), l => l.Url == "https://example.com/c");

        // A renamed export file is still recognised as the same collection through content overlap.
        var fourth = await repo.ImportFileAsync(secondEntries, secondTree, Source("bookmarks-2026-12-19.html"));
        Assert.True(fourth.IsRecognizedSource);
        Assert.Equal(first.SourceId, fourth.SourceId);

        var sources = await repo.GetImportSourcesAsync();
        var source = Assert.Single(sources);
        Assert.Equal(first.SourceId, source.Id);
        Assert.Equal("bookmarks.html", source.Name);
        Assert.Equal("Chromium", source.Browser);
        Assert.Equal(4, source.ImportCount);
        Assert.Equal(4, source.BookmarkCount);
        Assert.Equal(4, source.FolderCount);

        var runs = await repo.GetImportRunsAsync(source.Id);
        Assert.Equal(4, runs.Count);
        Assert.False(runs[^1].IsRecognizedSource);
        Assert.True(runs[0].IsRecognizedSource);
        Assert.Equal("bookmarks.html", runs[0].SourceName);
        Assert.Single(runs.Single(r => r.Id == second.RunId).Diff.Added);
    }
}
