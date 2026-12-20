using System.IO.Compression;
using System.Net;
using System.Text;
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
        // Synchronized links are stored in reference-counted virtual folders, not normal folders.
        Assert.Equal(string.Empty, link.FolderPath);
        Assert.Equal(["GitHub Stars / octo"], link.VirtualFolderPaths);
        Assert.True(link.IsVirtual);
        Assert.Equal(1, link.ReferenceCount);
        Assert.Empty(await repo.GetFoldersAsync());
        Assert.Contains(await repo.GetVirtualFoldersAsync(), f => f.Path == "GitHub Stars / octo");
        Assert.Contains(await repo.GetVirtualFoldersAsync(), f => f.Path == "GitHub Stars");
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
        Assert.Equal(1, merge.Shared);
        Assert.Equal(0, merge.Skipped);

        var only = Assert.Single(await repo.GetLinksAsync());
        Assert.Equal(existing.Id, only.Id);
        Assert.Equal("My custom title", only.Title);
        // The collision is resolved by sharing the existing link into a virtual folder instead of
        // duplicating it or moving its normal folder.
        Assert.Equal(string.Empty, only.FolderPath);
        Assert.Equal(2, only.ReferenceCount);
        Assert.True(only.IsVirtual);
        Assert.Equal(["Synced Repos"], only.VirtualFolderPaths);
        Assert.Empty(await repo.GetFoldersAsync());
        Assert.Equal("Synced Repos", Assert.Single(await repo.GetVirtualFoldersAsync()).Path);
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

    [Fact]
    public void WeeklyParser_HelloGitHub_ParsesHistoricalAndTrackedLinks_WithoutMaintenanceNoise()
    {
        var markdown = """
            # 《HelloGitHub》第 128 期

            ## 内容

            ### Python 项目
            1、[alpha](https://hellogithub.com/periodical/statistics/click?target=https://github.com/octo/alpha)：第一个项目。来自 [@someone](https://hellogithub.com/user/abc) 的分享，[文档](https://docs.example.com/alpha)

            2、[beta](https://github.com/octo/beta)：历史直链项目。

            ![cover](https://raw.githubusercontent.com/521xueweihan/img_logo/master/logo/cover.jpg)

            ## 赞助
            - [sponsor](https://sponsor.example.com/)

            ## 声明
            [反馈](https://github.com/521xueweihan/HelloGitHub/issues/1)
            """;

        var links = WeeklyRepositoryParser.ParseIssue(LinkSyncKinds.HelloGitHubWeekly, markdown, 128);

        Assert.Equal(3, links.Count);
        var alpha = links.Single(l => l.Url == "https://github.com/octo/alpha");
        Assert.Equal("alpha", alpha.Title);
        Assert.Contains("第一个项目", alpha.Description);
        Assert.DoesNotContain("@someone", alpha.Description);
        Assert.Equal("《HelloGitHub》第 128 期", alpha.IssueTitle);
        Assert.Equal(128, alpha.IssueNumber);
        Assert.Equal(2026, alpha.IssueYear);
        Assert.Equal(11, alpha.IssueMonth);
        Assert.Equal("Python 项目", alpha.Section);
        Assert.True(alpha.IsGitHubRepository);
        Assert.Equal("octo", alpha.GitHubOwner);
        Assert.Equal("alpha", alpha.GitHubRepo);

        var docs = links.Single(l => l.Url == "https://docs.example.com/alpha");
        Assert.Equal("文档", docs.Title);
        Assert.False(docs.IsGitHubRepository);

        var beta = links.Single(l => l.Url == "https://github.com/octo/beta");
        Assert.Equal("beta", beta.Title);
        Assert.Contains("历史直链项目", beta.Description);
        Assert.True(beta.IsGitHubRepository);

        Assert.DoesNotContain(links, l => l.Url.Contains("sponsor.example.com"));
        Assert.DoesNotContain(links, l => l.Url.Contains("hellogithub.com"));
        Assert.DoesNotContain(links, l => l.Url.Contains("/issues/"));
        Assert.DoesNotContain(links, l => l.Url.Contains("raw.githubusercontent.com"));
    }

    [Fact]
    public void WeeklyParser_RuanYifeng_ParsesContentLinks_AndSkipsBoilerplateSections()
    {
        var markdown = """
            # 科技爱好者周刊（第 424 期）：Awesome 仓库不再 awesome

            本杂志[开源](https://github.com/ruanyf/weekly)，欢迎[投稿](https://github.com/ruanyf/weekly/issues)。合作请[邮件联系](mailto:yifeng.ruan@gmail.com)。

            ## 封面图
            ![](https://cdn.beekka.com/blogimg/asset/202612/bg2026121719.webp)
            （[via](https://via.example.com/cover)）

            ## 科技动态
            1、一家机构称[每15天产生的 Token](https://www.sid.ai/research/llm-output)等于互联网信息量。

            2、[柯达公司](https://example.com/kodak)恢复生产缩微胶片（[视频](https://video.example.com/kodak)）。

            ## 文章
            1、[文章] [一个法国人在深圳的项目](https://living.example.com/post)（英文）

            一个描述，可以看[官网](https://living.example.com)。（[@someone](https://github.com/ruanyf/weekly/issues/15181) 投稿）

            2、一种工具（[中文](https://cn.example.com/tool)，[英文](https://en.example.com/tool)）。

            ## 本周金句
            1、
            这是一段引语。
            -- [作者](https://author.example.com/quote)

            ## 未来新栏目
            - [未来链接](https://future.example.com/new)

            ## 欢迎订阅
            [个人网站](https://www.ruanyifeng.com/blog)

            ## 历史上的本周
            - [旧刊](https://www.ruanyifeng.com/blog/2020/03/weekly-issue-97.html)
            """;

        var links = WeeklyRepositoryParser.ParseIssue(LinkSyncKinds.RuanYifengWeekly, markdown, 424);

        var urls = links.Select(l => l.Url).ToList();
        Assert.Contains("https://www.sid.ai/research/llm-output", urls);
        Assert.Contains("https://example.com/kodak", urls);
        Assert.Contains("https://video.example.com/kodak", urls);
        Assert.Contains("https://living.example.com/post", urls);
        Assert.Contains("https://living.example.com/", urls);
        Assert.Contains("https://cn.example.com/tool", urls);
        Assert.Contains("https://en.example.com/tool", urls);
        Assert.Contains("https://author.example.com/quote", urls);
        Assert.Contains("https://future.example.com/new", urls);

        Assert.DoesNotContain(urls, u => u.Contains("github.com/ruanyf/weekly"));
        Assert.DoesNotContain(urls, u => u.Contains("mailto:"));
        Assert.DoesNotContain(urls, u => u.Contains("via.example.com"));
        Assert.DoesNotContain(urls, u => u.Contains("ruanyifeng.com"));
        Assert.DoesNotContain(urls, u => u.Contains("cdn.example.com"));

        var inline = links.Single(l => l.Url == "https://www.sid.ai/research/llm-output");
        Assert.Equal("每15天产生的 Token", inline.Title);
        Assert.Contains("一家机构称", inline.Description);
        Assert.Equal("科技动态", inline.Section);
        Assert.Equal("科技爱好者周刊（第 424 期）：Awesome 仓库不再 awesome", inline.IssueTitle);
        Assert.Equal(424, inline.IssueNumber);
        Assert.Equal(2026, inline.IssueYear);
        Assert.Equal(12, inline.IssueMonth);

        var article = links.Single(l => l.Url == "https://living.example.com/post");
        Assert.Equal("一个法国人在深圳的项目", article.Title);
        Assert.Contains("一个描述", article.Description);
        Assert.DoesNotContain("@someone", article.Description);
        Assert.Equal("文章", article.Section);

        var future = links.Single(l => l.Url == "https://future.example.com/new");
        Assert.Equal("未来新栏目", future.Section);
        Assert.False(future.IsGitHubRepository);
    }

    [Fact]
    public void WeeklyParser_IssueFileRecognition_MatchesOnlyChineseIssueFiles()
    {
        Assert.True(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.HelloGitHubWeekly, "HelloGitHub-master/content/HelloGitHub128.md", out var hg));
        Assert.Equal(128, hg);
        Assert.False(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.HelloGitHubWeekly, "HelloGitHub-master/content/en/HelloGitHub128.md", out _));
        Assert.False(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.HelloGitHubWeekly, "HelloGitHub-master/content/contributors.md", out _));

        Assert.True(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.RuanYifengWeekly, "weekly-master/docs/issue-424.md", out var weekly));
        Assert.Equal(424, weekly);
        Assert.False(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.RuanYifengWeekly, "weekly-master/docs/subjects/go.md", out _));
        Assert.False(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.GitHubStars, "weekly-master/docs/issue-424.md", out _));

        Assert.True(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.EryajfWeekly,
            "learning-weekly-main/docs/06.2026年/23学习周刊-总第266期-2026年第23周.md",
            out var eryajf));
        Assert.Equal(266, eryajf);
        Assert.False(WeeklyRepositoryParser.TryGetIssueNumber(
            LinkSyncKinds.EryajfWeekly, "learning-weekly-main/README.md", out _));
    }

    private static byte[] CreateZipArchive(params (string Path, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }

    [Fact]
    public async Task LinkSyncService_WeeklySource_ParsesArchive_FiltersGitHubOnly_AndMergesBothLinkKinds()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var zip = CreateZipArchive(
            ("HelloGitHub-master/content/HelloGitHub01.md", """
                # 《HelloGitHub》第 1 期
                ## 内容
                ### Python 项目
                1、[alpha](https://github.com/octo/alpha)：旧描述
                2、[docs](https://docs.example.com/alpha)：文档链接
                """),
            ("HelloGitHub-master/content/HelloGitHub02.md", """
                # 《HelloGitHub》第 2 期
                ## 内容
                ### Python 项目
                1、[alpha](https://hellogithub.com/periodical/statistics/click?target=https://github.com/octo/alpha)：新描述
                2、[Newer](https://example.com/newer)：新项目
                """),
            ("HelloGitHub-master/content/en/HelloGitHub02.md", """
                # HelloGitHub 2
                ## Content
                ### Python
                1、[english](https://example.com/english-only)：ignored
                """),
            ("HelloGitHub-master/content/contributors.md", "1、[maintainer](https://example.com/contributor)：ignored"));

        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.Host == "codeload.github.com")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(zip),
                };
            return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        });
        var service = new LinkSyncService(repo, new GitHubService(new HttpClient(handler)));

        var source = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "HelloGitHub",
            Kind = LinkSyncKinds.HelloGitHubWeekly,
            Owner = "ignored",
            TargetFolder = "Weekly / HelloGitHub",
            OnlyGitHubRepos = false,
        });
        Assert.Equal(string.Empty, source.Owner);
        Assert.Equal(LinkSyncKinds.HelloGitHubWeekly, source.Kind);

        var run = await service.SyncSourceAsync(source.Id, "tok");
        Assert.Equal(3, run.Total);
        Assert.Equal(3, run.NewCount);
        Assert.Contains(handler.RequestLog, r => r.Uri!.Host == "codeload.github.com");
        Assert.Contains(handler.RequestLog, r => r.Uri!.AbsolutePath.EndsWith("/521xueweihan/HelloGitHub/zip/HEAD", StringComparison.Ordinal));
        Assert.All(handler.RequestLog.Where(r => r.Uri!.Host == "codeload.github.com"), r => Assert.Null(r.AuthorizationParameter));

        var items = await repo.GetSyncItemsAsync(source.Id);
        Assert.Equal(3, items.Count);
        var alpha = items.Single(i => i.Url == "https://github.com/octo/alpha");
        Assert.Equal("alpha", alpha.Title);
        Assert.Contains("新描述", alpha.Description);
        Assert.Equal(2, alpha.IssueNumber);
        Assert.Equal("《HelloGitHub》第 2 期", alpha.IssueTitle);
        Assert.Equal("Python 项目", alpha.Section);
        Assert.Equal("octo", alpha.Owner);
        Assert.Equal("alpha", alpha.RepoName);
        Assert.Equal(string.Empty, alpha.FullName);

        // Newest issue appears first; duplicates across issues keep the newest description.
        Assert.Equal(alpha.Id, items[0].Id);
        Assert.DoesNotContain(items, i => i.Url.Contains("english-only"));
        Assert.DoesNotContain(items, i => i.Url.Contains("contributor"));

        var docs = items.Single(i => i.Url == "https://docs.example.com/alpha");
        var merge = await repo.MergeSyncItemsAsync(source.Id, [alpha.Id, docs.Id]);
        Assert.Equal(2, merge.Added);

        var links = await repo.GetLinksAsync();
        var alphaLink = links.Single(l => l.Url == "https://github.com/octo/alpha");
        Assert.True(alphaLink.IsGitHub);
        Assert.Equal("octo", alphaLink.GitHubOwner);
        Assert.Equal("alpha", alphaLink.GitHubRepo);
        Assert.Equal(string.Empty, alphaLink.FolderPath);
        Assert.Equal(["Weekly / HelloGitHub / 《HelloGitHub》第 2 期"], alphaLink.VirtualFolderPaths);
        Assert.Equal(LinkSyncKinds.HelloGitHubWeekly, alphaLink.SourceBrowser);
        Assert.Contains("github", alphaLink.Tags);

        var docsLink = links.Single(l => l.Url == "https://docs.example.com/alpha");
        Assert.Equal(string.Empty, docsLink.FolderPath);
        Assert.Equal(["Weekly / HelloGitHub / 《HelloGitHub》第 1 期"], docsLink.VirtualFolderPaths);
        Assert.False(docsLink.IsGitHub);
        Assert.Equal(string.Empty, docsLink.GitHubOwner);
        Assert.Equal(string.Empty, docsLink.GitHubRepo);
        Assert.Null(docsLink.GitHubSyncedAtUtc);
        Assert.DoesNotContain("github", docsLink.Tags);

        // Turning on the "GitHub repositories only" option drops non-GitHub staged items.
        source.OnlyGitHubRepos = true;
        Assert.True(await repo.UpdateSyncSourceAsync(source));
        var filtered = await service.SyncSourceAsync(source.Id, null);
        Assert.Equal(1, filtered.Total);
        Assert.Equal(2, filtered.RemovedCount);
        var remaining = await repo.GetSyncItemsAsync(source.Id);
        Assert.Equal("https://github.com/octo/alpha", Assert.Single(remaining).Url);
        var persisted = await repo.GetSyncSourceAsync(source.Id);
        Assert.NotNull(persisted);
        Assert.True(persisted!.OnlyGitHubRepos);
        var removed = (await repo.GetSyncItemsAsync(source.Id, includeRemoved: true))
            .Single(i => i.Url == "https://docs.example.com/alpha");
        Assert.False(removed.IsInSource);
    }

    [Fact]
    public void WeeklyParser_Eryajf_ParsesLegacySections_WithFrontMatterDate_AndNoMaintenanceLinks()
    {
        var markdown = """
            ---
            title: 学习周刊-总第290期-2026年第47周
            date: 2026-11-19 22:37:19
            categories:
              - 周刊
              - 学习周刊
              - 2026年
            ---

            ### 前言
            周刊维护在：[https://github.com/eryajf/learning-weekly](https://github.com/eryajf/learning-weekly)，请提交 issue。
            [RSS](https://wiki.eryajf.net/learning-weekly.xml)

            ### 1，优秀项目
            ------
            - 项目地址：[cindy](https://github.com/makecindy/cindy)
            - 项目说明：一个基于 TypeScript 开发的开源 AI 助手。
              ![](https://t.eryajf.net/imgs/2026/10/example.webp)
            - 相关文章：[README](https://github.com/makecindy/cindy/blob/main/README.md)
            ---
            - 项目地址：[site](https://example.com/tool)
            - 项目说明：一个网站工具。
            ---

            ### 2，优秀文章
            ---
            - [一篇好文章](https://example.com/post)
            - 如题，值得阅读。
            ---
            - [向作者说明](https://github.com/eryajf/learning-weekly/issues/123)

            ### 3，优秀博客
            ---
            - 博客地址：[Example Blog](https://blog.example.com/)
            - 简单说明：一个技术博客。
            ---

            ::: note 申明
            Copyright [二丫讲梵](https://wiki.eryajf.net) 版权所有
            :::
            """;

        var links = WeeklyRepositoryParser.ParseIssue(LinkSyncKinds.EryajfWeekly, markdown, 290);

        Assert.Equal(5, links.Count);
        Assert.Equal("学习周刊-总第290期-2026年第47周", links[0].IssueTitle);
        Assert.Equal(290, links[0].IssueNumber);
        Assert.Equal(2026, links[0].IssueYear);
        Assert.Equal(11, links[0].IssueMonth);

        var project = links.Single(l => l.Url == "https://github.com/makecindy/cindy");
        Assert.Equal("cindy", project.Title);
        Assert.Equal("一个基于 TypeScript 开发的开源 AI 助手。", project.Description);
        Assert.Equal("优秀项目", project.Section);
        Assert.True(project.IsGitHubRepository);
        Assert.Equal("makecindy", project.GitHubOwner);
        Assert.Equal("cindy", project.GitHubRepo);

        var readme = links.Single(l => l.Url == "https://github.com/makecindy/cindy/blob/main/README.md");
        Assert.Equal("README", readme.Title);
        Assert.Equal("一个基于 TypeScript 开发的开源 AI 助手。", readme.Description);

        var article = links.Single(l => l.Url == "https://example.com/post");
        Assert.Equal("一篇好文章", article.Title);
        Assert.Contains("如题", article.Description);
        Assert.Equal("优秀文章", article.Section);

        var blog = links.Single(l => l.Url == "https://blog.example.com/");
        Assert.Equal("Example Blog", blog.Title);
        Assert.Equal("一个技术博客。", blog.Description);
        Assert.Equal("优秀博客", blog.Section);

        Assert.DoesNotContain(links, l => l.Url.Contains("eryajf/learning-weekly"));
        Assert.DoesNotContain(links, l => l.Url.Contains("learning-weekly.xml"));
        Assert.DoesNotContain(links, l => l.Url == "https://wiki.eryajf.net");
        Assert.DoesNotContain(links, l => l.Url.Contains("t.eryajf.net"));
    }

    [Fact]
    public void WeeklyParser_Eryajf_ParsesMarkdownProjectHeadingFormat()
    {
        var markdown = """
            ---
            title: 学习周刊-总第263期-2026年第20周
            date: 2026-05-14 21:59:53
            ---

            ### 前言
            周刊维护在：[https://github.com/eryajf/learning-weekly](https://github.com/eryajf/learning-weekly)

            ## 🤖 项目：Chorus-AIDLC/Chorus

            ![cover](https://t.eryajf.net/t/202603/08/example.png)

            **🔗 地址：** [https://github.com/Chorus-AIDLC/Chorus](https://github.com/Chorus-AIDLC/Chorus/blob/main/README.zh.md)

            **🏷️ 标签**： #AGPL-3-0 #TypeScript

            **📝 简介：** 一个 AI Agent 协作平台。

            ## 📱 项目：QingGeTech/OneDroid

            **🔗 地址：** [https://github.com/QingGeTech/OneDroid](https://github.com/QingGeTech/OneDroid)

            **📝 简介：** 一个 Android 工具箱。
            """;

        var links = WeeklyRepositoryParser.ParseIssue(LinkSyncKinds.EryajfWeekly, markdown, 263);

        Assert.Equal(2, links.Count);
        var chorus = links.Single(l => l.Url == "https://github.com/Chorus-AIDLC/Chorus/blob/main/README.zh.md");
        Assert.Equal("Chorus-AIDLC/Chorus", chorus.Title);
        Assert.Equal("一个 AI Agent 协作平台。", chorus.Description);
        Assert.Equal("项目", chorus.Section);
        Assert.True(chorus.IsGitHubRepository);
        Assert.Equal("Chorus-AIDLC", chorus.GitHubOwner);
        Assert.Equal("Chorus", chorus.GitHubRepo);
        Assert.Equal(263, chorus.IssueNumber);
        Assert.Equal(2026, chorus.IssueYear);
        Assert.Equal(5, chorus.IssueMonth);

        var oneDroid = links.Single(l => l.Url == "https://github.com/QingGeTech/OneDroid");
        Assert.Equal("QingGeTech/OneDroid", oneDroid.Title);
        Assert.Equal("一个 Android 工具箱。", oneDroid.Description);
    }

    [Fact]
    public void WeeklyParser_ResolvesIssueDates_ForHistoricalAndFutureFormats()
    {
        var hg = WeeklyRepositoryParser.ParseIssue(LinkSyncKinds.HelloGitHubWeekly, """
            # 《HelloGitHub》第 100 期
            ## 内容
            ### Python 项目
            1、[alpha](https://github.com/octo/alpha)：项目
            """, 100);
        Assert.Equal(2024, hg[0].IssueYear);
        Assert.Equal(7, hg[0].IssueMonth);

        var ruanyfOld = WeeklyRepositoryParser.ParseIssue(LinkSyncKinds.RuanYifengWeekly, """
            # 每周分享第 1 期
            ![](http://www.ruanyifeng.com/blogimg/asset/2018/bg2018042301.png)
            ## 新闻
            1、[alpha](https://example.com/alpha)
            """, 1);
        Assert.Equal(2018, ruanyfOld[0].IssueYear);
        Assert.Equal(4, ruanyfOld[0].IssueMonth);
    }

    private static SyncItemRecord WeeklyItem(
        string url,
        string title,
        string issueTitle,
        int issueNumber,
        int year,
        int month)
    {
        return new SyncItemRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Url = url,
            NormalizedUrl = UrlNormalizerForTest(url),
            Title = title,
            Description = "Weekly description",
            IsInSource = true,
            IssueTitle = issueTitle,
            IssueNumber = issueNumber,
            IssueYear = year,
            IssueMonth = month,
            FirstSeenAtUtc = DateTimeOffset.UtcNow,
            LastSeenAtUtc = DateTimeOffset.UtcNow,
        };
    }

    [Fact]
    public async Task WeeklyMerge_DefaultsToIssueFolders_AndSupportsYearMonthFlatLayouts()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var source = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "学习周刊",
            Kind = LinkSyncKinds.EryajfWeekly,
            TargetFolder = "学习周刊",
            FolderLayout = "",
        });
        Assert.Equal(WeeklyFolderLayouts.Issue, source.FolderLayout);
        await repo.ApplySyncSnapshotAsync(source.Id, [
            WeeklyItem("https://example.com/a", "A", "学习周刊-总第2期", 2, 2026, 5),
            WeeklyItem("https://example.com/b", "B", "学习周刊-总第1期", 1, 2025, 12),
            WeeklyItem("https://example.com/c", "C", "学习周刊-总第2期：A/B", 2, 2026, 5),
        ]);
        var items = await repo.GetSyncItemsAsync(source.Id);
        var mergeIssue = await repo.MergeSyncItemsAsync(source.Id, items.Select(i => i.Id).ToList());
        Assert.Equal(3, mergeIssue.Added);
        var links = await repo.GetLinksAsync();
        Assert.Equal(["学习周刊 / 学习周刊-总第2期"], links.Single(l => l.Url == "https://example.com/a").VirtualFolderPaths);
        Assert.Equal(["学习周刊 / 学习周刊-总第1期"], links.Single(l => l.Url == "https://example.com/b").VirtualFolderPaths);
        Assert.Equal(["学习周刊 / 学习周刊-总第2期：A B"], links.Single(l => l.Url == "https://example.com/c").VirtualFolderPaths);
        Assert.All(links, l => Assert.Equal(string.Empty, l.FolderPath));
        Assert.Empty(await repo.GetFoldersAsync());

        source.FolderLayout = WeeklyFolderLayouts.Year;
        await repo.UpdateSyncSourceAsync(source);
        await repo.ApplySyncSnapshotAsync(source.Id, [
            WeeklyItem("https://example.com/d", "D", "学习周刊-总第3期", 3, 2026, 6),
            WeeklyItem("https://example.com/e", "E", "学习周刊-总第4期", 4, 2025, 1),
        ]);
        var yearItems = await repo.GetSyncItemsAsync(source.Id);
        await repo.MergeSyncItemsAsync(source.Id, yearItems.Select(i => i.Id).ToList());
        links = await repo.GetLinksAsync();
        Assert.Equal(["学习周刊 / 2026"], links.Single(l => l.Url == "https://example.com/d").VirtualFolderPaths);
        Assert.Equal(["学习周刊 / 2025"], links.Single(l => l.Url == "https://example.com/e").VirtualFolderPaths);

        source.FolderLayout = WeeklyFolderLayouts.Month;
        await repo.UpdateSyncSourceAsync(source);
        await repo.ApplySyncSnapshotAsync(source.Id, [
            WeeklyItem("https://example.com/f", "F", "学习周刊-总第5期", 5, 2026, 6),
            WeeklyItem("https://example.com/g", "G", "学习周刊-总第6期", 6, 2025, 1),
        ]);
        var monthItems = await repo.GetSyncItemsAsync(source.Id);
        await repo.MergeSyncItemsAsync(source.Id, monthItems.Select(i => i.Id).ToList());
        links = await repo.GetLinksAsync();
        Assert.Equal(["学习周刊 / 2026-06"], links.Single(l => l.Url == "https://example.com/f").VirtualFolderPaths);
        Assert.Equal(["学习周刊 / 2025-01"], links.Single(l => l.Url == "https://example.com/g").VirtualFolderPaths);

        source.FolderLayout = WeeklyFolderLayouts.Flat;
        await repo.UpdateSyncSourceAsync(source);
        await repo.ApplySyncSnapshotAsync(source.Id, [
            WeeklyItem("https://example.com/h", "H", "学习周刊-总第7期", 7, 2026, 7),
        ]);
        var flatItems = await repo.GetSyncItemsAsync(source.Id);
        await repo.MergeSyncItemsAsync(source.Id, flatItems.Select(i => i.Id).ToList());
        links = await repo.GetLinksAsync();
        Assert.Equal(["学习周刊"], links.Single(l => l.Url == "https://example.com/h").VirtualFolderPaths);

        var persisted = await repo.GetSyncSourceAsync(source.Id);
        Assert.NotNull(persisted);
        Assert.Equal(WeeklyFolderLayouts.Flat, persisted!.FolderLayout);
    }
}
