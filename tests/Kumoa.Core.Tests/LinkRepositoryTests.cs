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
    public async Task AnalysisTags_AreReplacedWithoutTouchingManualOrGitHubTags()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://github.com/octo/hello", "hello", "", "", ["manual-tag"]);
        await repo.AddLinkAsync(link, link.Tags);

        var info = new GitHubRepoInfo("octo", "hello", "octo/hello", "Say hello", 1234, 56, "C#", ["cli", "demo"], "MIT", "https://example.com", "main", "https://github.com/octo/hello", false);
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

        var indexes = repo.Orm.Ado.Query<string>(
            "select name from sqlite_master where type = 'index' and name not like 'sqlite_%';");
        foreach (var expected in new[]
                 {
                     "idx_kumoa_link_normalized_url",
                     "idx_kumoa_link_imported_at",
                     "idx_kumoa_link_created_at",
                     "idx_kumoa_link_folder",
                     "idx_kumoa_link_status",
                     "uk_kumoa_tag_normalized_name",
                     "idx_kumoa_link_tag_tag",
                 })
        {
            Assert.Contains(expected, indexes);
        }

        var uniqueIndexSql = repo.Orm.Ado.Query<string>(
            "select sql from sqlite_master where type = 'index' and name = 'idx_kumoa_link_normalized_url';").Single();
        Assert.Contains("UNIQUE", uniqueIndexSql, StringComparison.OrdinalIgnoreCase);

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
}
