using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class LinkRepositoryTests
{
    private static BookmarkEntry Entry(string url, string title = "Title", string folder = "Folder", params string[] tags) => new()
    {
        Url = url,
        Title = title,
        FolderPath = folder,
        SourceBrowser = "Chromium",
        SourceFile = "bookmarks.html",
        Tags = [.. tags],
    };

    [Fact]
    public async Task Initialize_ImportAndDeduplicate_WorksEndToEnd()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var result = await repo.ImportAsync(
        [
            Entry("https://example.com/a", "First", "Reading", "legacy", "news"),
            Entry("https://example.com/a/", "Duplicate trailing slash"),
            Entry("https://example.com/a#section", "Duplicate fragment"),
            Entry("javascript:alert(1)", "Bad"),
            Entry("https://example.com/b", "Second", "Dev"),
        ]);

        Assert.Equal(5, result.Total);
        Assert.Equal(2, result.Added);
        Assert.Equal(3, result.Skipped);

        var links = await repo.GetLinksAsync();
        Assert.Equal(2, links.Count);
        var first = Assert.Single(links, l => l.Url == "https://example.com/a");
        Assert.Equal(["legacy", "news"], first.Tags.OrderBy(t => t));
        Assert.Equal("Reading", first.FolderPath);
        Assert.Equal(AnalysisStatus.New, first.AnalysisStatus);

        // Importing the same bookmarks again adds nothing.
        var secondRun = await repo.ImportAsync([Entry("https://example.com/a"), Entry("https://example.com/c")]);
        Assert.Equal(1, secondRun.Added);
        Assert.Equal(1, secondRun.Skipped);
    }

    [Fact]
    public async Task AddLink_ReturnsFalseForDuplicates_AndStoresNormalizedTags()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var link = LinkFactory.CreateManual("HTTPS://Example.com:443/Path/", "  My title  ", "Folder", "Notes", ["  #Tag  ", "tag", "two words"]);
        Assert.True(await repo.AddLinkAsync(link, link.Tags));

        var duplicate = LinkFactory.CreateManual("https://example.com/Path", "Other", "", "", []);
        Assert.False(await repo.AddLinkAsync(duplicate));

        var saved = Assert.Single(await repo.GetLinksAsync());
        Assert.Equal("My title", saved.Title);
        Assert.Equal("example.com", saved.Domain);
        Assert.Equal(["Tag", "two-words"], saved.Tags.OrderBy(t => t));
        Assert.Equal("Manual", saved.SourceBrowser);
    }

    [Fact]
    public void LinkRecord_ContentEquals_SkipsUnchangedReloads_AndDetectsChanges()
    {
        var link = LinkFactory.CreateManual("https://github.com/octo/demo", "demo", "Folder", "Notes", ["tag"]);
        link.Summary = "Summary";
        link.AnalyzedAtUtc = DateTimeOffset.Parse("2026-12-19T10:00:00Z");
        link.GitHubLanguages = [new GitHubLanguageShare("C#", 100), new GitHubLanguageShare("Shell", 50)];
        link.Tags = ["github", "C#", "tag"];

        var reloaded = link.Clone();
        Assert.True(link.ContentEquals(reloaded));

        reloaded.Summary = "Updated summary";
        Assert.False(link.ContentEquals(reloaded));

        reloaded = link.Clone();
        reloaded.GitHubLanguages = [new GitHubLanguageShare("C#", 100)];
        Assert.False(link.ContentEquals(reloaded));

        reloaded = link.Clone();
        reloaded.Tags = ["github", "tag", "C#"];
        Assert.False(link.ContentEquals(reloaded));
    }

    [Fact]
    public async Task UpdateGitHub_SortsLanguages_AndFallsBackToTopLanguage()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://github.com/octo/multi", "multi", "", "", []);
        await repo.AddLinkAsync(link, []);

        var info = new GitHubRepoInfo(
            "octo", "multi", "octo/multi", "Multi-language repo", 5, 1, "", ["demo"], "MIT",
            "", "main", "https://github.com/octo/multi", false,
            Languages: [new GitHubLanguageShare("Lua", 250), new GitHubLanguageShare("C++", 750), new GitHubLanguageShare("Ignored", 0)]);
        await repo.UpdateGitHubAsync(link.Id, info);

        var saved = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(saved);
        Assert.Equal("C++", saved!.GitHubLanguage);
        Assert.Equal(
            [new GitHubLanguageShare("C++", 750), new GitHubLanguageShare("Lua", 250)],
            saved.GitHubLanguages);
        Assert.Contains("C++", saved.Tags);
        Assert.DoesNotContain("Ignored", saved.Tags);
    }

    [Fact]
    public async Task MarkGitHubDmca_PreservesTagsAcrossArchive_AndSuccessfulSyncClearsIt()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://github.com/octo/blocked", "blocked", "", "", ["keep-me"]);
        await repo.AddLinkAsync(link, ["keep-me"]);

        await repo.MarkGitHubDmcaAsync(link.Id);
        await repo.SetArchivedAsync(link.Id, true);
        var archived = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(archived);
        Assert.True(archived!.GitHubDmca);
        Assert.True(archived.IsArchived);
        Assert.Equal(AnalysisStatus.Skipped, archived.AnalysisStatus);
        Assert.Contains("DMCA", archived.Tags);
        Assert.Contains("keep-me", archived.Tags);

        // Successful GitHub sync clears the DMCA flag/tag and returns the link to the pending queue.
        var info = new GitHubRepoInfo("octo", "blocked", "octo/blocked", "Back again", 10, 2, "C#", ["cli"], "MIT",
            "", "main", "https://github.com/octo/blocked", false);
        await repo.UpdateGitHubAsync(link.Id, info);
        var recovered = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(recovered);
        Assert.False(recovered!.GitHubDmca);
        Assert.Equal(AnalysisStatus.New, recovered.AnalysisStatus);
        Assert.Contains("keep-me", recovered.Tags);
        Assert.Contains("github", recovered.Tags);
        Assert.DoesNotContain("DMCA", recovered.Tags);
    }

    [Fact]
    public async Task AnalysisTags_AreReplacedWithoutTouchingManualOrGitHubTags()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://github.com/octo/hello", "hello", "", "", ["manual-tag"]);
        await repo.AddLinkAsync(link, link.Tags);

        var info = new GitHubRepoInfo(
            "octo", "hello", "octo/hello", "Say hello", 1234, 56, "C#", ["cli", "demo"], "MIT",
            "https://example.com", "main", "https://github.com/octo/hello", false,
            LatestReleaseTag: "v1.0.0",
            LatestReleaseAtUtc: DateTimeOffset.Parse("2026-01-02T03:04:05Z"),
            LatestCommitAtUtc: DateTimeOffset.Parse("2026-02-03T04:05:06Z"),
            LatestCommitSha: "abc1234def5678",
            Languages: [new GitHubLanguageShare("C#", 7000), new GitHubLanguageShare("Shell", 3000)]);
        await repo.UpdateGitHubAsync(link.Id, info);

        await repo.UpdateAnalysisSuccessAsync(link.Id, "A friendly greeting tool.", "工具", ["greeting", "CLI", "  #greeting "], "Test Provider", "test-model");
        var afterFirst = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(afterFirst);
        Assert.Equal(AnalysisStatus.Done, afterFirst!.AnalysisStatus);
        Assert.Equal("A friendly greeting tool.", afterFirst.Summary);
        Assert.Equal("工具", afterFirst.Category);
        Assert.Equal("Test Provider", afterFirst.AnalysisProviderName);
        Assert.Equal("test-model", afterFirst.AnalysisModel);
        Assert.NotNull(afterFirst.AnalyzedAtUtc);
        Assert.Equal(1234, afterFirst.GitHubStars);
        Assert.Equal(["cli", "demo"], afterFirst.GitHubTopics);
        Assert.Equal("C#", afterFirst.GitHubLanguage);
        Assert.Equal(
            [new GitHubLanguageShare("C#", 7000), new GitHubLanguageShare("Shell", 3000)],
            afterFirst.GitHubLanguages);
        Assert.Equal("v1.0.0", afterFirst.GitHubLatestReleaseTag);
        Assert.Equal(DateTimeOffset.Parse("2026-01-02T03:04:05Z"), afterFirst.GitHubLatestReleaseAtUtc);
        Assert.Equal("abc1234def5678", afterFirst.GitHubLatestCommitSha);
        Assert.Equal(DateTimeOffset.Parse("2026-02-03T04:05:06Z"), afterFirst.GitHubLatestCommitAtUtc);

        // manual-tag (manual), github/C#/cli/demo (github), greeting + CLI (llm; CLI reuses the existing "cli" tag
        // and the tag is listed only once even though two sources point at it).
        Assert.Equal(["C#", "cli", "demo", "github", "greeting", "manual-tag"], afterFirst.Tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase));

        // Re-analysis replaces only the LLM-sourced tags; GitHub and manual tags survive.
        await repo.UpdateAnalysisSuccessAsync(link.Id, "Updated summary.", "开发工具", ["hello-world", "dotnet"], "Test Provider", "test-model");
        var afterSecond = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(afterSecond);
        Assert.Equal("Updated summary.", afterSecond!.Summary);
        Assert.Equal(["C#", "cli", "demo", "dotnet", "github", "hello-world", "manual-tag"], afterSecond.Tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UpdateDetails_EditsFields_RejectsDuplicateUrls_AndReplacesTags()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var first = LinkFactory.CreateManual("https://example.com/one", "One", "Folder", "", ["old"]);
        var second = LinkFactory.CreateManual("https://example.com/two", "Two", "", "", []);
        await repo.AddLinkAsync(first, first.Tags);
        await repo.AddLinkAsync(second, second.Tags);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.UpdateDetailsAsync(first.Id, "One", "https://example.com/two/", "Folder", "", "", "", ["old"]));

        await repo.UpdateDetailsAsync(first.Id, "One edited", "https://github.com/octo/hello", "New folder", "Notes", "Summary kept", "Category", ["alpha", "beta"]);
        var updated = await repo.GetLinkAsync(first.Id);
        Assert.NotNull(updated);
        Assert.Equal("One edited", updated!.Title);
        Assert.Equal("https://github.com/octo/hello", updated.Url);
        Assert.Equal("New folder", updated.FolderPath);
        Assert.Equal("Summary kept", updated.Summary);
        Assert.True(updated.IsGitHub);
        Assert.Equal("octo", updated.GitHubOwner);
        Assert.Equal("hello", updated.GitHubRepo);
        Assert.Equal(["alpha", "beta"], updated.Tags.OrderBy(t => t));
    }

    [Fact]
    public async Task FavoriteDeleteAndCrashRecovery_WorkAsExpected()
    {
        using var temp = new TempDirectory();
        var dbPath = Path.Combine(temp.Path, "kumoa.db");
        var repo = new LinkRepository(dbPath);
        await repo.InitializeAsync();

        var link = LinkFactory.CreateManual("https://example.com/a", "A", "", "", ["only-on-a"]);
        await repo.AddLinkAsync(link, link.Tags);
        await repo.SetFavoriteAsync(link.Id, true);
        Assert.True((await repo.GetLinkAsync(link.Id))!.IsFavorite);

        // Simulate an analysis that was interrupted by a crash.
        await repo.SetAnalysisStateAsync(link.Id, AnalysisStatus.Analyzing, "");
        await repo.InitializeAsync();
        var recovered = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.New, recovered!.AnalysisStatus);

        await repo.DeleteLinksAsync([link.Id]);
        Assert.Empty(await repo.GetLinksAsync());
    }

    [Fact]
    public async Task ImportEmptyList_IsNoOp()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var result = await repo.ImportAsync([]);
        Assert.Equal(0, result.Total);
        Assert.Empty(await repo.GetLinksAsync());
    }

    [Fact]
    public async Task Initialize_UsesFreeSqlCodeFirstToCreateTablesAndIndexes()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var tables = repo.Orm.Ado.Query<string>(
            "select name from sqlite_master where type = 'table' and name like 'kumoa_%' order by name;");
        Assert.Contains("kumoa_link", tables);
        Assert.Contains("kumoa_tag", tables);
        Assert.Contains("kumoa_link_tag", tables);
        Assert.Contains("kumoa_folder", tables);
        Assert.Contains("kumoa_analysis_history", tables);
        Assert.Contains("kumoa_page_snapshot", tables);
        Assert.Contains("kumoa_import_source", tables);
        Assert.Contains("kumoa_import_run", tables);

        var indexes = repo.Orm.Ado.Query<string>(
            "select name from sqlite_master where type = 'index' and name not like 'sqlite_%';");
        foreach (var expected in new[]
                 {
                     "idx_kumoa_link_normalized_url",
                     "idx_kumoa_link_imported_at",
                     "idx_kumoa_link_created_at",
                     "idx_kumoa_link_folder",
                     "idx_kumoa_link_folder_id",
                     "idx_kumoa_link_sort_order",
                     "idx_kumoa_link_status",
                     "uk_kumoa_link_active_url",
                     "idx_kumoa_link_deleted",
                     "idx_kumoa_link_archived",
                     "uk_kumoa_tag_normalized_name",
                     "idx_kumoa_link_tag_tag",
                     "idx_kumoa_folder_path_key",
                     "uk_kumoa_folder_active_path",
                     "idx_kumoa_folder_deleted",
                     "idx_kumoa_folder_parent",
                     "idx_kumoa_folder_sort_order",
                     "idx_kumoa_analysis_history_link",
                     "idx_kumoa_page_snapshot_link",
                     "idx_kumoa_import_source_browser",
                     "idx_kumoa_import_run_source",
                 })
        {
            Assert.Contains(expected, indexes);
        }

        // Uniqueness now lives on nullable active keys so trashed rows never block re-adding a URL/path.
        var normalizedIndexSql = repo.Orm.Ado.Query<string>(
            "select sql from sqlite_master where type = 'index' and name = 'idx_kumoa_link_normalized_url';").Single();
        Assert.DoesNotContain("UNIQUE", normalizedIndexSql, StringComparison.OrdinalIgnoreCase);
        var activeUrlIndexSql = repo.Orm.Ado.Query<string>(
            "select sql from sqlite_master where type = 'index' and name = 'uk_kumoa_link_active_url';").Single();
        Assert.Contains("UNIQUE", activeUrlIndexSql, StringComparison.OrdinalIgnoreCase);
        var activePathIndexSql = repo.Orm.Ado.Query<string>(
            "select sql from sqlite_master where type = 'index' and name = 'uk_kumoa_folder_active_path';").Single();
        Assert.Contains("UNIQUE", activePathIndexSql, StringComparison.OrdinalIgnoreCase);

        // Schema sync is idempotent and keeps existing data.
        await repo.AddLinkAsync(LinkFactory.CreateManual("https://example.com/keep", "Keep", "", "", []), []);
        await repo.InitializeAsync();
        Assert.Single(await repo.GetLinksAsync());
    }

    [Fact]
    public async Task ConcurrentWrites_AreSerialisedAndAllSucceed()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var tasks = Enumerable.Range(0, 16).Select(async i =>
        {
            var link = LinkFactory.CreateManual($"https://example.com/concurrent/{i}", $"Concurrent {i}", "Stress", "", ["shared", $"tag-{i}"]);
            var added = await repo.AddLinkAsync(link, link.Tags);
            await repo.SetFavoriteAsync(link.Id, i % 2 == 0);
            await repo.UpdateAnalysisSuccessAsync(link.Id, $"Summary {i}", "Test", ["llm", $"llm-{i}"], "Fake", "model");
            return added;
        });

        var results = await Task.WhenAll(tasks);

        Assert.All(results, Assert.True);
        var links = await repo.GetLinksAsync();
        Assert.Equal(16, links.Count);
        Assert.All(links, link =>
        {
            Assert.Equal(AnalysisStatus.Done, link.AnalysisStatus);
            Assert.Contains("shared", link.Tags);
            Assert.Contains("llm", link.Tags);
            Assert.Equal(4, link.Tags.Count);
        });
    }

    private static BookmarkFolder Folder(string name, int order, params BookmarkFolder[] children)
        => new() { Name = name, SortOrder = order, Children = [.. children] };

    [Fact]
    public async Task Import_PreservesDeepFolderHierarchyEmptyFoldersAndOrder()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        BookmarkFolder[] tree =
        [
            Folder("Root A", 0,
                Folder("Empty child", 0),
                Folder("Sub", 1,
                    Folder("Deep", 0,
                        Folder("Deepest", 0)))),
            Folder("Root B", 1,
                Folder("Dev / Ops", 0)),
        ];
        BookmarkEntry[] entries =
        [
            new()
            {
                Url = "https://example.com/root-a",
                Title = "Root link",
                FolderPath = "Root A",
                FolderSegments = ["Root A"],
                SourceBrowser = "Chromium",
            },
            new()
            {
                Url = "https://example.com/deep",
                Title = "Deep link",
                FolderPath = "Root A / Sub / Deep / Deepest",
                FolderSegments = ["Root A", "Sub", "Deep", "Deepest"],
                SourceBrowser = "Chromium",
                Tags = ["deep"],
            },
            new()
            {
                Url = "https://example.com/slash",
                Title = "Slash folder link",
                FolderPath = "Root B / Dev / Ops",
                FolderSegments = ["Root B", "Dev / Ops"],
                SourceBrowser = "Chromium",
            },
        ];

        var result = await repo.ImportAsync(entries, tree);

        Assert.Equal(3, result.Added);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(7, result.FoldersAdded);

        var folders = await repo.GetFoldersAsync();
        Assert.Equal(7, folders.Count);
        var byPath = folders.ToDictionary(f => f.Path, StringComparer.Ordinal);
        Assert.Equal("Root A", byPath["Root A"].Name);
        Assert.Equal(string.Empty, byPath["Root A"].ParentId);
        Assert.Equal(0, byPath["Root A"].Depth);
        Assert.Equal(0, byPath["Root A"].SortOrder);
        Assert.Equal(byPath["Root A"].Id, byPath["Root A / Empty child"].ParentId);
        Assert.Equal(byPath["Root A"].Id, byPath["Root A / Sub"].ParentId);
        Assert.Equal(byPath["Root A / Sub"].Id, byPath["Root A / Sub / Deep"].ParentId);
        Assert.Equal(byPath["Root A / Sub / Deep"].Id, byPath["Root A / Sub / Deep / Deepest"].ParentId);
        Assert.Equal(3, byPath["Root A / Sub / Deep / Deepest"].Depth);
        // Folder names containing " / " stay a single segment.
        Assert.Equal("Dev / Ops", byPath["Root B / Dev / Ops"].Name);
        Assert.Equal(byPath["Root B"].Id, byPath["Root B / Dev / Ops"].ParentId);
        Assert.Equal(0, byPath["Root A / Empty child"].SortOrder);
        Assert.Equal(1, byPath["Root A / Sub"].SortOrder);
        Assert.Equal(1, byPath["Root B"].SortOrder);

        var links = (await repo.GetLinksAsync()).ToDictionary(l => l.Url, StringComparer.Ordinal);
        Assert.Equal(byPath["Root A"].Id, links["https://example.com/root-a"].FolderId);
        Assert.Equal(byPath["Root A / Sub / Deep / Deepest"].Id, links["https://example.com/deep"].FolderId);
        Assert.Equal("Root A / Sub / Deep / Deepest", links["https://example.com/deep"].FolderPath);
        Assert.Equal(byPath["Root B / Dev / Ops"].Id, links["https://example.com/slash"].FolderId);
        Assert.Equal("Root B / Dev / Ops", links["https://example.com/slash"].FolderPath);
        Assert.Equal([0, 1, 2], new[] { "https://example.com/root-a", "https://example.com/deep", "https://example.com/slash" }
            .Select(url => links[url].SortOrder));

        // Re-importing the same file reuses folders, skips duplicate links and adds a new empty folder.
        var second = await repo.ImportAsync(
            [entries[0]],
            [Folder("Root A", 0, Folder("Empty child", 0), Folder("Sub", 1, Folder("Brand new empty", 2)))]);
        Assert.Equal(0, second.Added);
        Assert.Equal(1, second.Skipped);
        Assert.Equal(1, second.FoldersAdded);
        var afterSecond = await repo.GetFoldersAsync();
        Assert.Equal(8, afterSecond.Count);
        Assert.Single(afterSecond, f => f.Path == "Root A / Sub / Brand new empty");
    }

    [Fact]
    public async Task Import_WithOnlyEmptyFolders_ImportsThem()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        BookmarkFolder[] tree =
        [
            Folder("Empty root", 0, Folder("Nested empty", 0)),
            Folder("Another empty", 1),
        ];
        var result = await repo.ImportAsync([], tree);

        Assert.Equal(0, result.Total);
        Assert.Equal(0, result.Added);
        Assert.Equal(3, result.FoldersAdded);
        Assert.Empty(await repo.GetLinksAsync());
        var folders = await repo.GetFoldersAsync();
        Assert.Equal(["Another empty", "Empty root", "Nested empty"], folders.Select(f => f.Name).OrderBy(n => n));
        var root = Assert.Single(folders, f => f.Name == "Empty root");
        var nested = Assert.Single(folders, f => f.Name == "Nested empty");
        Assert.Equal(root.Id, nested.ParentId);
        Assert.Equal("Empty root / Nested empty", nested.Path);
    }

    [Fact]
    public async Task ManualFolderPaths_CreateHierarchy_AndDeletingLinksKeepsFolders()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var link = LinkFactory.CreateManual("https://example.com/manual", "Manual", "Dev / Tools / CLI", "", []);
        await repo.AddLinkAsync(link, link.Tags);

        var folders = await repo.GetFoldersAsync();
        Assert.Equal(["Dev", "Dev / Tools", "Dev / Tools / CLI"], folders.Select(f => f.Path).OrderBy(p => p));
        var saved = Assert.Single(await repo.GetLinksAsync());
        var leaf = Assert.Single(folders, f => f.Path == "Dev / Tools / CLI");
        Assert.Equal(leaf.Id, saved.FolderId);
        Assert.Equal("Dev / Tools / CLI", saved.FolderPath);
        Assert.Equal(2, leaf.Depth);

        await repo.UpdateDetailsAsync(link.Id, "Manual", link.Url, "Dev/Misc", "", "", "", []);
        var updated = Assert.Single(await repo.GetLinksAsync());
        Assert.Equal("Dev / Misc", updated.FolderPath);
        var misc = Assert.Single(await repo.GetFoldersAsync(), f => f.Path == "Dev / Misc");
        Assert.Equal(misc.Id, updated.FolderId);

        await repo.DeleteLinksAsync([link.Id]);
        Assert.Empty(await repo.GetLinksAsync());
        // Empty imported/created folders are intentionally kept.
        Assert.Equal(4, (await repo.GetFoldersAsync()).Count);
    }

    [Fact]
    public async Task Initialize_BackfillsFolderTreeForLegacyFolderPaths()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var legacy = new LinkEntity
        {
            Id = "legacy-link",
            Url = "https://example.com/legacy",
            NormalizedUrl = "https://example.com/legacy",
            Title = "Legacy",
            FolderPath = "Archive / 2026 / Old",
            Domain = "example.com",
            CreatedAtUtc = DateTime.UtcNow,
            ImportedAtUtc = DateTime.UtcNow,
        };
        repo.Orm.Insert(legacy).ExecuteAffrows();

        await repo.InitializeAsync();

        var folders = await repo.GetFoldersAsync();
        Assert.Equal(["Archive", "Archive / 2026", "Archive / 2026 / Old"],
            folders.Select(f => f.Path).OrderBy(p => p));
        var link = await repo.GetLinkAsync("legacy-link");
        Assert.NotNull(link);
        var oldFolder = Assert.Single(folders, f => f.Path == "Archive / 2026 / Old");
        Assert.Equal(oldFolder.Id, link!.FolderId);
        Assert.Equal("Archive / 2026 / Old", link.FolderPath);
    }

    [Fact]
    public async Task FolderManagement_CreateRenameMoveAndDelete_KeepsTreeAndLinksInSync()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        BookmarkFolder[] tree =
        [
            Folder("Work", 0,
                Folder("Dev", 0, Folder("Sub", 0)),
                Folder("Archive", 1)),
            Folder("Reading", 1),
        ];
        BookmarkEntry[] entries =
        [
            new()
            {
                Url = "https://example.com/sub",
                Title = "Sub link",
                FolderPath = "Work / Dev / Sub",
                FolderSegments = ["Work", "Dev", "Sub"],
                SourceBrowser = "Chromium",
                Tags = ["only-sub"],
            },
            new()
            {
                Url = "https://example.com/reading",
                Title = "Reading link",
                FolderPath = "Reading",
                FolderSegments = ["Reading"],
                SourceBrowser = "Chromium",
            },
        ];
        await repo.ImportAsync(entries, tree);
        var folders = await repo.GetFoldersAsync();
        var work = folders.Single(f => f.Path == "Work");
        var dev = folders.Single(f => f.Path == "Work / Dev");
        var reading = folders.Single(f => f.Path == "Reading");

        // Create (root and nested) with duplicate protection and appended ordering.
        var createdRoot = await repo.AddFolderAsync(null, "Inbox");
        Assert.Equal("Inbox", createdRoot.Path);
        Assert.Equal(string.Empty, createdRoot.ParentId);
        Assert.Equal(2, createdRoot.SortOrder);
        var createdChild = await repo.AddFolderAsync(work.Id, "New child");
        Assert.Equal("Work / New child", createdChild.Path);
        Assert.Equal(2, createdChild.SortOrder);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.AddFolderAsync(work.Id, "new child"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.AddFolderAsync("missing", "X"));

        // Rename updates descendant paths and link caches; collisions are rejected.
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RenameFolderAsync(dev.Id, "Archive"));
        await repo.RenameFolderAsync(dev.Id, "Engineering");
        folders = await repo.GetFoldersAsync();
        var engineering = folders.Single(f => f.Id == dev.Id);
        Assert.Equal("Work / Engineering", engineering.Path);
        Assert.Equal("Work / Engineering / Sub", folders.Single(f => f.Name == "Sub").Path);
        var subLink = (await repo.GetLinksAsync()).Single(l => l.Url == "https://example.com/sub");
        Assert.Equal("Work / Engineering / Sub", subLink.FolderPath);
        Assert.Equal("Engineering", engineering.Name);

        // Move under another root updates the whole subtree; cycles/collisions are rejected.
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.MoveFolderAsync(dev.Id, folders.Single(f => f.Name == "Sub").Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.MoveFolderAsync("missing", reading.Id));
        await repo.MoveFolderAsync(dev.Id, reading.Id);
        folders = await repo.GetFoldersAsync();
        engineering = folders.Single(f => f.Id == dev.Id);
        var sub = folders.Single(f => f.Name == "Sub");
        Assert.Equal(reading.Id, engineering.ParentId);
        Assert.Equal("Reading / Engineering", engineering.Path);
        Assert.Equal("Reading / Engineering / Sub", sub.Path);
        Assert.Equal("Reading / Engineering / Sub", (await repo.GetLinksAsync()).Single(l => l.Url == "https://example.com/sub").FolderPath);

        // Move back to the root.
        await repo.MoveFolderAsync(dev.Id, string.Empty);
        folders = await repo.GetFoldersAsync();
        engineering = folders.Single(f => f.Id == dev.Id);
        Assert.Equal(string.Empty, engineering.ParentId);
        Assert.Equal("Engineering", engineering.Path);
        Assert.Equal("Engineering / Sub", folders.Single(f => f.Name == "Sub").Path);

        // Deleting a folder removes its subtree and links, keeps other content, and cleans orphan tags.
        var beforeCount = (await repo.GetFoldersAsync()).Count;
        var deleted = await repo.DeleteFolderAsync(engineering.Id);
        Assert.Equal(2, deleted.FoldersDeleted);
        Assert.Equal(1, deleted.LinksDeleted);
        folders = await repo.GetFoldersAsync();
        Assert.Equal(beforeCount - 2, folders.Count);
        Assert.DoesNotContain(folders, f => f.Name is "Engineering" or "Sub");
        var remaining = await repo.GetLinksAsync();
        var onlyReading = Assert.Single(remaining);
        Assert.Equal("https://example.com/reading", onlyReading.Url);
        // Deleted data stays in the trash with its tags until an explicit compact.
        var trashed = Assert.Single(await repo.GetDeletedLinksAsync());
        Assert.Equal("https://example.com/sub", trashed.Url);
        Assert.Contains("only-sub", trashed.Tags);
        Assert.Contains(repo.Orm.Select<TagEntity>().ToList(), tag => tag.Name == "only-sub");
        await repo.CompactAsync();
        Assert.DoesNotContain(repo.Orm.Select<TagEntity>().ToList(), tag => tag.Name == "only-sub");
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.DeleteFolderAsync("missing"));
    }
}
