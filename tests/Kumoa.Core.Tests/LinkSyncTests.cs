using System.Net;
using System.Text.Json;
using Kumoa.Core.Models;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class LinkSyncTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static object RepoObject(
        string owner,
        string name,
        bool fork = false,
        int stars = 10,
        string description = "Repository description")
        => new
        {
            name,
            full_name = $"{owner}/{name}",
            owner = new { login = owner },
            description,
            stargazers_count = stars,
            forks_count = 2,
            language = "C#",
            topics = new[] { "cli", "tools" },
            license = new { spdx_id = "MIT" },
            homepage = "https://example.com/project",
            default_branch = "main",
            html_url = $"https://github.com/{owner}/{name}",
            archived = false,
            fork,
            pushed_at = "2026-02-03T04:05:06Z",
        };

    [Theory]
    [InlineData("@Octo", "Octo")]
    [InlineData("  octo/  ", "octo")]
    [InlineData("https://github.com/octo/repo", "octo")]
    [InlineData("", "")]
    public void GitHubOwnerNames_Normalize(string raw, string expected)
        => Assert.Equal(expected, GitHubOwnerNames.Normalize(raw));

    [Theory]
    [InlineData("octo", true)]
    [InlineData("octo-cat", true)]
    [InlineData("", true)]
    [InlineData("-octo", false)]
    [InlineData("octo-", false)]
    [InlineData("octo_cat", false)]
    [InlineData("https://github.com/octo", false)]
    public void GitHubOwnerNames_Validate(string login, bool expected)
        => Assert.Equal(expected, GitHubOwnerNames.IsValid(login));

    [Fact]
    public async Task GitHubService_GetStarredRepositories_ParsesWrappedAndPlainItems_WithPagination()
    {
        var firstPage = "[" + string.Join(",", Enumerable.Repeat(
            JsonSerializer.Serialize(new
            {
                starred_at = "2026-01-02T03:04:05Z",
                repo = RepoObject("octo", "alpha", stars: 1234),
            }, JsonOptions), 100)) + "]";
        var secondPage = "[" + JsonSerializer.Serialize(RepoObject("octo", "beta", fork: true), JsonOptions) + "]";
        var handler = new StubHttpMessageHandler(request =>
        {
            var query = request.RequestUri!.Query;
            return StubHttpMessageHandler.Json(query.EndsWith("page=1", StringComparison.Ordinal) ? firstPage : secondPage);
        });
        var service = new GitHubService(new HttpClient(handler));

        var repos = await service.GetStarredRepositoriesAsync("octo", "tok-123");

        Assert.Equal(101, repos.Count);
        Assert.Equal("octo/alpha", repos[0].Repo.FullName);
        Assert.Equal(1234, repos[0].Repo.Stars);
        Assert.Equal("MIT", repos[0].Repo.License);
        Assert.Equal(["cli", "tools"], repos[0].Repo.Topics);
        Assert.Equal(DateTimeOffset.Parse("2026-01-02T03:04:05Z"), repos[0].StarredAtUtc);
        Assert.False(repos[0].IsFork);
        Assert.Equal("octo/beta", repos[^1].Repo.FullName);
        Assert.True(repos[^1].IsFork);
        Assert.Equal(2, handler.RequestLog.Count);
        Assert.All(handler.RequestLog, r =>
        {
            Assert.Equal("/users/octo/starred", r.Uri!.AbsolutePath);
            Assert.Equal("tok-123", r.AuthorizationParameter);
            Assert.Contains("star+json", r.Accept);
        });
        Assert.Contains("page=2", handler.RequestLog[1].Uri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GitHubService_GetStarredRepositories_CurrentAccountUsesUserEndpoint()
    {
        var body = "[" + JsonSerializer.Serialize(RepoObject("me", "mine"), JsonOptions) + "]";
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(body));
        var service = new GitHubService(new HttpClient(handler));

        var repos = await service.GetStarredRepositoriesAsync("  ", "tok");

        Assert.Single(repos);
        Assert.Equal("/user/starred", Assert.Single(handler.RequestLog).Uri!.AbsolutePath);
    }

    [Fact]
    public async Task GitHubService_GetRepositories_FallsBackToOrganization_AndFiltersForks()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/users/acme-org/repos", StringComparison.Ordinal))
                return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
            if (path == "/orgs/acme-org/repos")
            {
                var body = JsonSerializer.Serialize(new[]
                {
                    RepoObject("acme-org", "main-tool"),
                    RepoObject("acme-org", "forked-tool", fork: true),
                }, JsonOptions);
                return StubHttpMessageHandler.Json(body);
            }
            return StubHttpMessageHandler.Json("{}", HttpStatusCode.NotFound);
        });
        var service = new GitHubService(new HttpClient(handler));

        var withoutForks = await service.GetRepositoriesAsync("acme-org", null, includeForks: false);
        Assert.Single(withoutForks);
        Assert.Equal("acme-org/main-tool", withoutForks[0].Repo.FullName);
        Assert.Contains(handler.RequestLog, r => r.Uri!.AbsolutePath == "/users/acme-org/repos");
        Assert.Contains(handler.RequestLog, r => r.Uri!.AbsolutePath == "/orgs/acme-org/repos");

        var withForks = await service.GetRepositoriesAsync("acme-org", null, includeForks: true);
        Assert.Equal(2, withForks.Count);
        Assert.Contains(withForks, r => r.IsFork && r.Repo.Name == "forked-tool");
    }

    [Fact]
    public async Task GitHubService_GetRepositories_CurrentAccountRequiresToken_AndUsesUserRepos()
    {
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(
            "[" + JsonSerializer.Serialize(RepoObject("me", "owned"), JsonOptions) + "]"));
        var service = new GitHubService(new HttpClient(handler));

        await Assert.ThrowsAsync<GitHubApiException>(() => service.GetRepositoriesAsync("", null, includeForks: false));
        Assert.Empty(handler.RequestLog);

        var repos = await service.GetRepositoriesAsync("", "tok", includeForks: false);
        Assert.Single(repos);
        Assert.Equal("/user/repos", handler.RequestLog[0].Uri!.AbsolutePath);
        Assert.Contains("affiliation=owner", handler.RequestLog[0].Uri!.Query, StringComparison.Ordinal);
    }

    private static SyncItemRecord SyncItem(string owner, string name, int stars = 10, bool fork = false)
    {
        var url = $"https://github.com/{owner}/{name}";
        return new SyncItemRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Url = url,
            NormalizedUrl = UrlNormalizerForTest(url),
            Title = $"{owner}/{name}",
            Description = "Repository description",
            FullName = $"{owner}/{name}",
            Owner = owner,
            RepoName = name,
            Stars = stars,
            Forks = 2,
            Language = "C#",
            Topics = ["cli", "tools"],
            License = "MIT",
            Homepage = "https://example.com",
            DefaultBranch = "main",
            HtmlUrl = url,
            Archived = false,
            IsFork = fork,
            IsInSource = true,
            FirstSeenAtUtc = DateTimeOffset.UtcNow,
            LastSeenAtUtc = DateTimeOffset.UtcNow,
        };
    }

    private static string UrlNormalizerForTest(string url)
    {
        Kumoa.Core.Utilities.UrlNormalizer.TryNormalize(url, out var normalized, out _);
        return normalized;
    }

    [Fact]
    public async Task SyncSources_StageItems_WithoutTouchingLibrary_AndMergeSelectedOnly()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var source = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Stars of octo",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "octo",
            TargetFolder = "GitHub Stars / octo",
            SyncMode = SyncModes.Auto,
            IntervalHours = 12,
        });
        Assert.Equal("octo", source.Owner);
        Assert.Equal(12, source.IntervalHours);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Duplicate",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "OCTO",
        }));

        var run = await repo.ApplySyncSnapshotAsync(source.Id,
        [
            SyncItem("octo", "alpha", stars: 10),
            SyncItem("octo", "beta", stars: 20),
        ]);
        Assert.Equal(2, run.Total);
        Assert.Equal(2, run.NewCount);
        Assert.Equal(0, run.RemovedCount);
        Assert.Empty(await repo.GetLinksAsync());

        var sources = await repo.GetSyncSourcesAsync();
        var listed = Assert.Single(sources);
        Assert.Equal(2, listed.ItemCount);
        Assert.Equal(2, listed.PendingCount);
        Assert.Equal(0, listed.MergedCount);
        Assert.Equal(SyncModes.Auto, listed.SyncMode);

        var items = await repo.GetSyncItemsAsync(source.Id);
        Assert.Equal(["octo/alpha", "octo/beta"], items.Select(i => i.Title));
        Assert.All(items, i => Assert.False(i.IsMerged));

        var merge = await repo.MergeSyncItemsAsync(source.Id, [items[0].Id]);
        Assert.Equal(1, merge.Added);
        Assert.Equal(0, merge.Existing);
        Assert.Equal(0, merge.Skipped);
        var link = Assert.Single(await repo.GetLinksAsync());
        Assert.Equal("octo/alpha", link.Title);
        Assert.Equal("https://github.com/octo/alpha", link.Url);
        Assert.Equal("GitHub Stars / octo", link.FolderPath);
        Assert.Equal(LinkSyncKinds.GitHubStars, link.SourceBrowser);
        Assert.True(link.IsGitHub);
        Assert.Equal("octo", link.GitHubOwner);
        Assert.Equal("alpha", link.GitHubRepo);
        Assert.Equal(10, link.GitHubStars);
        Assert.Equal("C#", link.GitHubLanguage);
        Assert.Equal("MIT", link.GitHubLicense);
        Assert.Contains("github", link.Tags);
        Assert.Contains("C#", link.Tags);
        Assert.Contains("cli", link.Tags);
        Assert.Equal(AnalysisStatus.New, link.AnalysisStatus);

        var refreshed = Assert.Single(await repo.GetSyncSourcesAsync());
        Assert.Equal(1, refreshed.PendingCount);
        Assert.Equal(1, refreshed.MergedCount);
        items = await repo.GetSyncItemsAsync(source.Id);
        Assert.True(items[0].IsMerged);
        Assert.Equal(link.Id, items[0].MergedLinkId);
        Assert.False(items[1].IsMerged);

        // Refreshing the remote list updates metadata and hides vanished items without losing the merge.
        var secondRun = await repo.ApplySyncSnapshotAsync(source.Id, [SyncItem("octo", "alpha", stars: 999)]);
        Assert.Equal(1, secondRun.Total);
        Assert.Equal(0, secondRun.NewCount);
        Assert.Equal(1, secondRun.RemovedCount);
        items = await repo.GetSyncItemsAsync(source.Id);
        var alpha = Assert.Single(items);
        Assert.Equal(999, alpha.Stars);
        Assert.True(alpha.IsMerged);
        Assert.Equal(link.Id, alpha.MergedLinkId);
        var allItems = await repo.GetSyncItemsAsync(source.Id, includeRemoved: true);
        Assert.Equal(2, allItems.Count);
        var beta = allItems.Single(i => i.Title == "octo/beta");
        Assert.False(beta.IsInSource);
        refreshed = Assert.Single(await repo.GetSyncSourcesAsync());
        Assert.Equal(1, refreshed.ItemCount);
        Assert.Equal(1, refreshed.MergedCount);
        Assert.Equal(0, refreshed.LastSyncNewCount);
        Assert.Equal(1, refreshed.LastSyncRemovedCount);

        var skippedMerge = await repo.MergeSyncItemsAsync(source.Id, [beta.Id]);
        Assert.Equal(0, skippedMerge.Added);
        Assert.Equal(1, skippedMerge.Skipped);
        Assert.Single(await repo.GetLinksAsync());
    }

    [Fact]
    public async Task SyncMerge_MarksExistingLibraryLink_WithoutDuplicate()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var existing = LinkFactory.CreateManual("https://github.com/octo/existing", "My custom title", "", "notes", []);
        Assert.True(await repo.AddLinkAsync(existing, []));
        var source = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Repos",
            Kind = LinkSyncKinds.GitHubRepos,
            Owner = "octo",
            TargetFolder = "Synced Repos",
        });
        await repo.ApplySyncSnapshotAsync(source.Id, [SyncItem("octo", "existing")]);

        var item = Assert.Single(await repo.GetSyncItemsAsync(source.Id));
        Assert.True(item.IsInLibrary);
        Assert.False(item.IsMerged);
        Assert.Equal(existing.Id, item.ExistingLinkId);

        var merge = await repo.MergeSyncItemsAsync(source.Id, [item.Id]);
        Assert.Equal(0, merge.Added);
        Assert.Equal(1, merge.Existing);
        Assert.Equal(0, merge.Skipped);

        var only = Assert.Single(await repo.GetLinksAsync());
        Assert.Equal(existing.Id, only.Id);
        Assert.Equal("My custom title", only.Title);
        Assert.Empty(await repo.GetFoldersAsync());
        item = Assert.Single(await repo.GetSyncItemsAsync(source.Id));
        Assert.True(item.IsMerged);
        Assert.Equal(existing.Id, item.MergedLinkId);

        var again = await repo.MergeSyncItemsAsync(source.Id, [item.Id]);
        Assert.Equal(0, again.Added);
        Assert.Equal(0, again.Existing);
        Assert.Equal(1, again.Skipped);
    }

    [Fact]
    public async Task DeleteSyncSource_SoftDeletesSourceAndItems_ButKeepsMergedLinks()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var source = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Stars",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "octo",
        });
        await repo.ApplySyncSnapshotAsync(source.Id, [SyncItem("octo", "alpha"), SyncItem("octo", "beta")]);
        var items = await repo.GetSyncItemsAsync(source.Id);
        await repo.MergeSyncItemsAsync(source.Id, [items[0].Id]);

        Assert.True(await repo.DeleteSyncSourceAsync(source.Id));
        Assert.Empty(await repo.GetSyncSourcesAsync());
        Assert.Null(await repo.GetSyncSourceAsync(source.Id));
        Assert.Empty(await repo.GetSyncItemsAsync(source.Id, includeRemoved: true));
        Assert.Single(await repo.GetLinksAsync());

        var deletedSources = repo.Orm.Select<SyncSourceEntity>()
            .DisableGlobalFilter("soft_delete")
            .Where(s => s.Id == source.Id)
            .ToList();
        Assert.True(Assert.Single(deletedSources).IsDeleted);
        var allItems = repo.Orm.Select<SyncItemEntity>()
            .DisableGlobalFilter("soft_delete")
            .Where(i => i.SourceId == source.Id)
            .ToList();
        Assert.Equal(2, allItems.Count);
        Assert.All(allItems, i => Assert.True(i.IsDeleted));

        // Explicit compaction purges the soft-deleted sync rows and leaves the library link intact.
        await repo.CompactAsync();
        Assert.Empty(repo.Orm.Select<SyncSourceEntity>().DisableGlobalFilter("soft_delete").Where(s => s.Id == source.Id).ToList());
        Assert.Empty(repo.Orm.Select<SyncItemEntity>().DisableGlobalFilter("soft_delete").Where(i => i.SourceId == source.Id).ToList());
        Assert.Single(await repo.GetLinksAsync());
    }

    [Fact]
    public async Task LinkSyncService_SyncsStarredList_RecordsFailure_AndAutoScheduleHonorsInterval()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var requests = 0;
        var body = "[" + JsonSerializer.Serialize(RepoObject("octo", "alpha", stars: 77), JsonOptions) + "]";
        var handler = new StubHttpMessageHandler(request =>
        {
            requests++;
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/users/octo/starred")
                return StubHttpMessageHandler.Json(body);
            if (path == "/users/auto/starred")
                return StubHttpMessageHandler.Json(body);
            return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        });
        var service = new LinkSyncService(repo, new GitHubService(new HttpClient(handler)));

        var manual = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Stars",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "octo",
            SyncMode = SyncModes.Manual,
        });
        var result = await service.SyncSourceAsync(manual.Id, "tok");
        Assert.Equal(1, result.Total);
        Assert.Equal(1, result.NewCount);
        var item = Assert.Single(await repo.GetSyncItemsAsync(manual.Id));
        Assert.Equal("octo/alpha", item.Title);
        Assert.Equal(77, item.Stars);
        Assert.Empty(await repo.GetLinksAsync());
        manual = (await repo.GetSyncSourceAsync(manual.Id))!;
        Assert.NotNull(manual.LastSyncAtUtc);
        Assert.Equal(string.Empty, manual.LastSyncError);

        var broken = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Broken",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "missing",
        });
        await Assert.ThrowsAsync<GitHubApiException>(() => service.SyncSourceAsync(broken.Id, "tok"));
        broken = (await repo.GetSyncSourceAsync(broken.Id))!;
        Assert.Null(broken.LastSyncAtUtc);
        Assert.NotNull(broken.LastAttemptAtUtc);
        Assert.False(string.IsNullOrWhiteSpace(broken.LastSyncError));
        Assert.Empty(await repo.GetSyncItemsAsync(broken.Id));

        var auto = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Auto",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "auto",
            SyncMode = SyncModes.Auto,
            IntervalHours = 24,
        });
        var requestsBefore = requests;
        var due = await service.SyncDueSourcesAsync("tok");
        var autoResult = Assert.Single(due);
        Assert.Equal(auto.Id, autoResult.SourceId);
        Assert.Equal(requestsBefore + 1, requests);
        Assert.Empty(await service.SyncDueSourcesAsync("tok"));
        Assert.Equal(requestsBefore + 1, requests);

        // Manual sources are never picked up by the automatic scheduler.
        var manualAfter = (await repo.GetSyncSourceAsync(manual.Id))!;
        Assert.Single(await repo.GetSyncItemsAsync(manualAfter.Id));
    }
}
