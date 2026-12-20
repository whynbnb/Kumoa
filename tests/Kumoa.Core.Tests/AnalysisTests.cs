using System.Net;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class AnalysisResponseParserTests
{
    [Fact]
    public void Parse_AcceptsPlainJson()
    {
        var result = AnalysisResponseParser.Parse("""{"summary":"A useful tool.","tags":["dev","tools","#dotnet"],"category":"Developer Tools"}""");

        Assert.Equal("A useful tool.", result.Summary);
        Assert.Equal(["dev", "tools", "dotnet"], result.Tags);
        Assert.Equal("Developer Tools", result.Category);
    }

    [Fact]
    public void Parse_HandlesThinkBlocksMarkdownFencesAndSurroundingProse()
    {
        const string raw = """
            <think>Let me think about the tags first.</think>
            Here is the result:
            ```json
            {"summary": "  SQLite docs\nfor developers. ", "tags": ["sqlite", "database", "sqlite", "open source"], "category": "Reference"}
            ```
            Hope this helps!
            """;

        var result = AnalysisResponseParser.Parse(raw);

        Assert.Equal("SQLite docs for developers.", result.Summary);
        Assert.Equal(["sqlite", "database", "open-source"], result.Tags);
        Assert.Equal("Reference", result.Category);
    }

    [Fact]
    public void Parse_AcceptsCommaSeparatedTagsAndTruncatesLongText()
    {
        var summary = new string('a', 1500);
        var result = AnalysisResponseParser.Parse($"{{\"summary\":\"{summary}\",\"tags\":\"one, two , ,three\",\"category\":\"{new string('c', 70)}\"}}");

        Assert.Equal(1201, result.Summary.Length);
        Assert.EndsWith("…", result.Summary);
        Assert.Equal(["one", "two", "three"], result.Tags);
        Assert.Equal(48, result.Category.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{\"tags\":[\"a\"]}")]
    [InlineData("{\"summary\":\"   \"}")]
    [InlineData("[1,2,3]")]
    public void Parse_ThrowsForInvalidOrEmptyResponses(string raw)
        => Assert.Throws<AnalysisParseException>(() => AnalysisResponseParser.Parse(raw));
}

public class LlmEndpointTests
{
    [Theory]
    [InlineData("https://api.openai.com/v1", "https://api.openai.com/v1")]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1")]
    [InlineData("http://192.168.1.50:3425", "http://192.168.1.50:3425/v1")]
    [InlineData("http://localhost:11434/", "http://localhost:11434/v1")]
    [InlineData("https://gateway.example.com/openai/v1", "https://gateway.example.com/openai/v1")]
    public void NormalizeBaseUrl_AppendsV1OnlyWhenPathIsEmpty(string input, string expected)
        => Assert.Equal(expected, LlmEndpoint.NormalizeBaseUrl(input));

    [Theory]
    [InlineData("")]
    [InlineData("not-a-url")]
    [InlineData("ftp://example.com/v1")]
    public void NormalizeBaseUrl_RejectsInvalidValues(string input)
        => Assert.Throws<ArgumentException>(() => LlmEndpoint.NormalizeBaseUrl(input));

    [Fact]
    public void Validate_ReportsMissingFieldsInOrder()
    {
        Assert.Equal(LlmValidationError.NameRequired, LlmEndpoint.Validate(new LlmProviderConfig()));
        Assert.Equal(LlmValidationError.BaseUrlInvalid, LlmEndpoint.Validate(new LlmProviderConfig { Name = "x", BaseUrl = "nope" }));
        Assert.Equal(LlmValidationError.ApiKeyRequired, LlmEndpoint.Validate(new LlmProviderConfig { Name = "x", BaseUrl = "https://example.com/v1" }));
        Assert.Equal(LlmValidationError.ModelRequired, LlmEndpoint.Validate(new LlmProviderConfig { Name = "x", BaseUrl = "https://example.com/v1", ApiKey = "k" }));
        Assert.Equal(LlmValidationError.None, LlmEndpoint.Validate(new LlmProviderConfig { Name = "x", BaseUrl = "https://example.com/v1", ApiKey = "k", Model = "m" }));
    }
}

public class LinkAnalysisServiceTests
{
    private sealed class FakeAnalyzer : ILinkAnalyzer
    {
        private readonly Func<int, string, string, CancellationToken, Task<string>> _handler;

        public FakeAnalyzer(Func<int, string, string, CancellationToken, Task<string>> handler)
        {
            _handler = handler;
        }

        public List<string> Inputs { get; } = [];
        public List<string> Instructions { get; } = [];
        public int Calls { get; private set; }

        public Task<string> CompleteAsync(LlmProviderConfig provider, ProxyOptions proxy, string instructions, string input, CancellationToken ct = default)
        {
            Calls++;
            Inputs.Add(input);
            Instructions.Add(instructions);
            return _handler(Calls, instructions, input, ct);
        }

        public Task<LlmProviderTestResult> TestAsync(LlmProviderConfig provider, ProxyOptions proxy, bool chinese, CancellationToken ct = default)
            => Task.FromResult(new LlmProviderTestResult(true, "ok", TimeSpan.FromMilliseconds(5), "OK"));
    }

    private const string RepoJson = """
        {
          "name": "hello", "full_name": "octo/hello", "description": "A friendly greeting tool",
          "stargazers_count": 1234, "forks_count": 56, "language": "C#",
          "topics": ["cli", "demo"], "license": { "spdx_id": "MIT" },
          "homepage": "https://hello.example.com", "default_branch": "main",
          "html_url": "https://github.com/octo/hello", "archived": false,
          "owner": { "login": "octo" }
        }
        """;

    private const string RepoReadme = "# Hello\n[![Build](badge.svg)](https://ci.example.com)\nHello **world** helper library.\n<img src=\"x.png\">";

    private static (LinkRepository Repo, GitHubService GitHub, PageMetadataService Pages, StubHttpMessageHandler GitHubHandler, StubHttpMessageHandler PageHandler) CreateServices(TempDirectory temp)
    {
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        repo.InitializeAsync().GetAwaiter().GetResult();

        var githubHandler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/repos/octo/hello")
                return StubHttpMessageHandler.Json(RepoJson);
            if (path == "/repos/octo/hello/languages")
                return StubHttpMessageHandler.Json("""{"C#": 4000, "Shell": 500}""");
            if (path == "/repos/octo/hello/readme")
                return StubHttpMessageHandler.Text(RepoReadme, "text/plain");
            if (path == "/repos/octo/hello/releases/latest")
                return StubHttpMessageHandler.Json("""{"tag_name":"v1.2.3","published_at":"2026-01-02T03:04:05Z"}""");
            if (path == "/repos/octo/hello/commits")
                return StubHttpMessageHandler.Json("""[{"sha":"abc1234def5678","commit":{"committer":{"date":"2026-02-03T04:05:06Z"}}}]""");
            return StubHttpMessageHandler.Json("{\"message\":\"Not Found\"}", HttpStatusCode.NotFound);
        });
        var pageHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "<html><head><title>Widgets Explained</title><meta name=\"description\" content=\"A practical guide to widgets.\"><meta property=\"og:site_name\" content=\"Widget Blog\"></head><body><script>ignored()</script><h1>Widgets</h1><p>This body text is all about useful widgets and how to build them.</p></body></html>",
                System.Text.Encoding.UTF8,
                "text/html"),
        });

        return (
            repo,
            new GitHubService(new HttpClient(githubHandler)),
            new PageMetadataService(new HttpClient(pageHandler)),
            githubHandler,
            pageHandler);
    }

    private static LinkRecord Entry(string url, string title, string folder = "")
        => LinkFactory.FromBookmark(new BookmarkEntry { Url = url, Title = title, FolderPath = folder, SourceBrowser = "Chromium" });

    private static LlmProviderConfig Provider => new() { Name = "Fake", BaseUrl = "http://localhost:1/v1", ApiKey = "secret-key", Model = "fake-model" };

    [Fact]
    public async Task ImportPreview_LoadsPageAndAnalyzesWithoutPersisting()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, pageHandler) = CreateServices(temp);
        var draft = Entry("https://example.com/widgets", "Widgets");
        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult(
            """{"summary":"A practical guide to widgets.","tags":["widgets","guide"],"category":"Reference"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        var context = new AnalysisContext("en-US", "ghp_test_token", FetchPageMetadata: true, new ProxyOptions("", true));

        var loaded = await service.LoadImportPreviewAsync(draft, context);

        Assert.NotNull(loaded.Page);
        Assert.Equal("Widgets Explained", loaded.Page!.Title);
        Assert.False(loaded.HasAnalysis);
        Assert.Single(pageHandler.RequestLog);
        Assert.Empty(await repo.GetLinksAsync());

        var analyzed = await service.AnalyzeImportPreviewAsync(loaded, Provider, context);

        Assert.True(analyzed.HasAnalysis);
        Assert.Equal("A practical guide to widgets.", analyzed.Analysis!.Summary);
        Assert.Equal("Reference", analyzed.Analysis.Category);
        Assert.Equal(["widgets", "guide"], analyzed.Analysis.Tags);
        Assert.Equal("Fake", analyzed.ProviderName);
        Assert.Equal("fake-model", analyzed.Model);
        Assert.Equal(1, analyzer.Calls);
        Assert.Contains("Widgets Explained", analyzer.Inputs[0]);
        Assert.Empty(await repo.GetLinksAsync());
        Assert.Empty(await repo.GetPageSnapshotsAsync(draft.Id));
    }

    [Fact]
    public async Task ImportPreview_GitHubLoadsRepositoryAndAnalyzesWithoutPersisting()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, githubHandler, _) = CreateServices(temp);
        var draft = Entry("https://github.com/octo/hello", "hello");
        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult(
            """{"summary":"Hello is a friendly greeting library.","tags":["greeting","cli"],"category":"Developer Tools"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        var context = new AnalysisContext("en-US", "ghp_test_token", FetchPageMetadata: true, new ProxyOptions("", true));

        var loaded = await service.LoadImportPreviewAsync(draft, context);

        Assert.NotNull(loaded.Repo);
        Assert.Equal("octo/hello", loaded.Repo!.FullName);
        Assert.Equal("A friendly greeting tool", loaded.Repo.Description);
        Assert.Equal(1234, loaded.Repo.Stars);
        Assert.False(loaded.GitHubDmca);
        Assert.Empty(await repo.GetLinksAsync());

        var analyzed = await service.AnalyzeImportPreviewAsync(loaded, Provider, context);

        Assert.True(analyzed.HasAnalysis);
        Assert.Equal("Hello is a friendly greeting library.", analyzed.Analysis!.Summary);
        Assert.Contains("octo/hello", analyzer.Inputs[0]);
        Assert.Contains("A friendly greeting tool", analyzer.Inputs[0]);
        Assert.DoesNotContain(githubHandler.RequestLog, r => r.Uri!.AbsolutePath.Contains("commits", StringComparison.Ordinal) && r.AuthorizationParameter != "ghp_test_token");
        Assert.Empty(await repo.GetLinksAsync());
    }

    [Fact]
    public async Task AnalyzeGitHubLink_EnrichesRepositoryThenPromptsWithRepoDataAndReadme()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, githubHandler, pageHandler) = CreateServices(temp);
        var link = Entry("https://github.com/octo/hello/issues/1", "Issue #1 · octo/hello");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult(
            """{"summary":"Hello is a friendly greeting library for C#.","tags":["greeting","CLI tool","#demo"],"category":"Developer Tools"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        var context = new AnalysisContext("en-US", "ghp_test_token", FetchPageMetadata: true, new ProxyOptions("", true));

        var outcome = await service.AnalyzeAsync(link, Provider, context);

        Assert.True(outcome.GitHubSynced);
        Assert.Equal(string.Empty, outcome.Warning);
        Assert.Equal(["greeting", "CLI-tool", "demo"], outcome.Tags);
        Assert.Single(analyzer.Inputs);
        Assert.Contains("octo/hello", analyzer.Inputs[0]);
        Assert.Contains("A friendly greeting tool", analyzer.Inputs[0]);
        Assert.Contains("Stars: 1234", analyzer.Inputs[0]);
        Assert.Contains("Hello **world** helper library", analyzer.Inputs[0]);
        Assert.Contains("English", analyzer.Instructions[0]);
        Assert.DoesNotContain("[![Build]", analyzer.Inputs[0]);
        Assert.Empty(pageHandler.RequestLog);

        Assert.Equal(5, githubHandler.RequestLog.Count);
        Assert.All(githubHandler.RequestLog, r =>
        {
            Assert.Equal("Bearer", r.AuthorizationScheme);
            Assert.Equal("ghp_test_token", r.AuthorizationParameter);
        });

        var saved = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(saved);
        Assert.Equal(AnalysisStatus.Done, saved!.AnalysisStatus);
        Assert.Equal("Hello is a friendly greeting library for C#.", saved.Summary);
        Assert.Equal("Developer Tools", saved.Category);
        Assert.Equal("Fake", saved.AnalysisProviderName);
        Assert.Equal("fake-model", saved.AnalysisModel);
        Assert.Equal(1234, saved.GitHubStars);
        Assert.Equal(56, saved.GitHubForks);
        Assert.Equal("C#", saved.GitHubLanguage);
        Assert.Equal(
            [new GitHubLanguageShare("C#", 4000), new GitHubLanguageShare("Shell", 500)],
            saved.GitHubLanguages);
        Assert.Equal("MIT", saved.GitHubLicense);
        Assert.Equal(["cli", "demo"], saved.GitHubTopics);
        Assert.NotNull(saved.GitHubSyncedAtUtc);
        Assert.Equal("v1.2.3", saved.GitHubLatestReleaseTag);
        Assert.Equal(DateTimeOffset.Parse("2026-01-02T03:04:05Z"), saved.GitHubLatestReleaseAtUtc);
        Assert.Equal("abc1234def5678", saved.GitHubLatestCommitSha);
        Assert.Equal(DateTimeOffset.Parse("2026-02-03T04:05:06Z"), saved.GitHubLatestCommitAtUtc);
        Assert.Contains("Latest release: v1.2.3 (2026-01-02)", analyzer.Inputs[0]);
        Assert.Contains("Latest commit: 2026-02-03 (abc1234)", analyzer.Inputs[0]);
        Assert.Contains("Languages: C# 88.9%, Shell 11.1%", analyzer.Inputs[0]);
        Assert.Contains("github", saved.Tags);
        Assert.Contains("C#", saved.Tags);
        Assert.Contains("greeting", saved.Tags);
        Assert.Contains("CLI-tool", saved.Tags);
    }

    [Fact]
    public async Task AnalyzeRegularLink_FetchesPageMetadataAndIncludesItInPrompt()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, pageHandler) = CreateServices(temp);
        var link = Entry("https://blog.example.com/post", "A short bookmark title", "Reading");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult(
            """{"summary":"A hands-on guide to building widgets.","tags":["widgets","guide","frontend"],"category":"Learning"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        var context = new AnalysisContext("zh-CN", "", FetchPageMetadata: true, new ProxyOptions("", true));

        var outcome = await service.AnalyzeAsync(link, Provider, context);

        Assert.False(outcome.GitHubSynced);
        Assert.Single(pageHandler.RequestLog);
        Assert.Contains("Widgets Explained", analyzer.Inputs[0]);
        Assert.Contains("A practical guide to widgets.", analyzer.Inputs[0]);
        Assert.Contains("useful widgets", analyzer.Inputs[0]);
        Assert.DoesNotContain("ignored()", analyzer.Inputs[0]);
        Assert.Contains("Simplified Chinese", analyzer.Instructions[0]);

        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal("A practical guide to widgets.", saved!.Description);
        Assert.Equal("A short bookmark title", saved.Title); // the user's saved title is preserved
        Assert.Equal(AnalysisStatus.Done, saved.AnalysisStatus);

        // The fetched page metadata is kept as a page snapshot history entry.
        var snapshot = Assert.Single(await repo.GetPageSnapshotsAsync(link.Id));
        Assert.Equal("Widgets Explained", snapshot.Title);
        Assert.Equal("A practical guide to widgets.", snapshot.Description);
        Assert.Equal("Widget Blog", snapshot.SiteName);
        Assert.Contains("useful widgets", snapshot.Excerpt);
        Assert.Equal(PageFetchMethods.Http, snapshot.FetchMethod);

        // The successful LLM run is recorded in the analysis history.
        var analysisHistory = Assert.Single(await repo.GetAnalysisHistoryAsync(link.Id));
        Assert.True(analysisHistory.Succeeded);
        Assert.Equal("A hands-on guide to building widgets.", analysisHistory.Summary);
        Assert.Equal("Learning", analysisHistory.Category);
        Assert.Equal("Fake", analysisHistory.ProviderName);
    }

    private sealed class FakePageRenderer : IBrowserPageRenderer
    {
        public int Calls { get; private set; }
        public Task<string?> RenderHtmlAsync(Uri uri, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<string?>("""<html><head><title>Rendered Page Title</title><meta name="description" content="Rendered description"></head><body><main><p>Rendered article body with enough detail for the model to summarize accurately.</p></main></body></html>""");
        }
    }

    [Fact]
    public async Task AnalyzeRegularLink_UsesRenderedContentWhenPageIsChallengeProtected()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var github = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound))));
        var pageHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""<html><head><title>Making sure you&#39;re not a bot!</title></head><body><script id="anubis_challenge"></script></body></html>""", System.Text.Encoding.UTF8, "text/html"),
        });
        var renderer = new FakePageRenderer();
        var pages = new PageMetadataService(new HttpClient(pageHandler), renderer);
        var link = Entry("https://loong123.cn/", "Loong 1-2-3");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult(
            """{"summary":"A LoongArch compatibility database.","tags":["loongarch","compatibility"],"category":"Reference"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        var context = new AnalysisContext("en-US", "", FetchPageMetadata: true, new ProxyOptions("", true), UseBrowserRender: true);

        var outcome = await service.AnalyzeAsync(link, Provider, context);

        Assert.Equal(1, renderer.Calls);
        Assert.Equal(1, analyzer.Calls);
        Assert.Contains("Rendered Page Title", analyzer.Inputs[0]);
        Assert.Contains("Rendered description", analyzer.Inputs[0]);
        Assert.DoesNotContain("not a bot", analyzer.Inputs[0]);
        Assert.False(outcome.Skipped);
        var snapshot = Assert.Single(await repo.GetPageSnapshotsAsync(link.Id));
        Assert.Equal("Rendered Page Title", snapshot.Title);
        Assert.Contains("Rendered article body", snapshot.Excerpt);
        Assert.Equal(PageFetchMethods.Cdp, snapshot.FetchMethod);
    }

    [Fact]
    public async Task AnalyzeRegularLink_CanSkipPageFetching()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, pageHandler) = CreateServices(temp);
        var link = Entry("https://blog.example.com/post", "Title only");
        await repo.AddLinkAsync(link, []);
        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult("""{"summary":"A link.","tags":["misc"],"category":"Other"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        await service.AnalyzeAsync(link, Provider, new AnalysisContext("en-US", "", FetchPageMetadata: false, new ProxyOptions("", true)));

        Assert.Empty(pageHandler.RequestLog);
        Assert.DoesNotContain("Widgets Explained", analyzer.Inputs[0]);
    }

    [Fact]
    public async Task Analyze_RepairsInvalidJsonWithOneExtraRequest()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, _) = CreateServices(temp);
        var link = Entry("https://example.com/article", "Article");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((call, _, _, _) => Task.FromResult(call == 1
            ? "Sure! The summary is that this is a helpful article about testing."
            : """{"summary":"A helpful article about testing.","tags":["testing","guide"],"category":"Learning"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        var outcome = await service.AnalyzeAsync(link, Provider, new AnalysisContext("en-US", "", false, new ProxyOptions("", true)));

        Assert.Equal(2, analyzer.Calls);
        Assert.Contains("Previous reply", analyzer.Inputs[1]);
        Assert.Equal("A helpful article about testing.", outcome.Summary);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.Done, saved!.AnalysisStatus);
    }

    [Fact]
    public async Task Analyze_RecordsFriendlyFailureAndPersistsFailedState()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, _) = CreateServices(temp);
        var link = Entry("https://example.com/article", "Article");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((_, _, _, _) => throw new LlmRequestException(LlmErrorKind.Authentication, "invalid api key"));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        var ex = await Assert.ThrowsAsync<AnalysisFailedException>(() =>
            service.AnalyzeAsync(link, Provider, new AnalysisContext("en-US", "", false, new ProxyOptions("", true))));

        Assert.Contains("Authentication failed", ex.Message);
        Assert.DoesNotContain("secret-key", ex.Message);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.Failed, saved!.AnalysisStatus);
        Assert.Contains("Authentication failed", saved.AnalysisError);
    }

    [Fact]
    public async Task Analyze_TwoInvalidJsonReplies_ThrowsInvalidResponseFailure()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, _) = CreateServices(temp);
        var link = Entry("https://example.com/article", "Article");
        await repo.AddLinkAsync(link, []);
        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult("still not json"));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        var ex = await Assert.ThrowsAsync<AnalysisFailedException>(() =>
            service.AnalyzeAsync(link, Provider, new AnalysisContext("zh-CN", "", false, new ProxyOptions("", true))));

        Assert.Contains("JSON", ex.Message);
        Assert.Equal(2, analyzer.Calls);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.Failed, saved!.AnalysisStatus);
    }

    [Fact]
    public async Task Analyze_CancellationResetsStateToNew()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, _) = CreateServices(temp);
        var link = Entry("https://example.com/article", "Article");
        await repo.AddLinkAsync(link, []);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new FakeAnalyzer(async (_, _, _, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return "{}";
        });
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        using var cts = new CancellationTokenSource();

        var analysisTask = service.AnalyzeAsync(link, Provider, new AnalysisContext("en-US", "", false, new ProxyOptions("", true)), cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => analysisTask);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.New, saved!.AnalysisStatus);
        Assert.Equal(string.Empty, saved.AnalysisError);
    }

    [Fact]
    public async Task Analyze_GitHubNotFound_FailsWithoutCallingLlm()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var githubHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound));
        var pageHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", "text/html"));
        var github = new GitHubService(new HttpClient(githubHandler));
        var pages = new PageMetadataService(new HttpClient(pageHandler));
        var link = Entry("https://github.com/octo/missing", "missing");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((_, _, _, _) => throw new InvalidOperationException("LLM must not be called when the repository is missing"));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        var ex = await Assert.ThrowsAsync<AnalysisFailedException>(() =>
            service.AnalyzeAsync(link, Provider, new AnalysisContext("en-US", "", false, new ProxyOptions("", true))));

        Assert.Contains("Repository not found", ex.Message);
        Assert.Equal(0, analyzer.Calls);
        Assert.Empty(pageHandler.RequestLog);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.Failed, saved!.AnalysisStatus);
        Assert.Equal(string.Empty, saved.Summary);
        Assert.Equal(string.Empty, saved.Category);
        Assert.Contains("Repository not found", saved.AnalysisError);
        Assert.DoesNotContain("github", saved.Tags);
        var history = Assert.Single(await repo.GetAnalysisHistoryAsync(link.Id));
        Assert.False(history.Succeeded);
        Assert.Contains("Repository not found", history.Error);
    }

    [Fact]
    public async Task Analyze_GitHubRateLimited_FailsWithoutCallingLlm()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var githubHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(
            """{"message":"API rate limit exceeded"}""", HttpStatusCode.Forbidden));
        var pageHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", "text/html"));
        var github = new GitHubService(new HttpClient(githubHandler));
        var pages = new PageMetadataService(new HttpClient(pageHandler));
        var link = Entry("https://github.com/octo/hello", "hello");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((_, _, _, _) => throw new InvalidOperationException("LLM must not be called when GitHub lookup fails"));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        var ex = await Assert.ThrowsAsync<AnalysisFailedException>(() =>
            service.AnalyzeAsync(link, Provider, new AnalysisContext("en-US", "", false, new ProxyOptions("", true))));

        Assert.Contains("rate limit", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, analyzer.Calls);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.Failed, saved!.AnalysisStatus);
        Assert.Equal(string.Empty, saved.Summary);
        Assert.Contains("rate limit", saved.AnalysisError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Analyze_GitHubSupplementaryFetchFailure_StillCompletesWithRepositoryData()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var githubHandler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/repos/octo/hello")
                return StubHttpMessageHandler.Json(RepoJson);
            if (path == "/repos/octo/hello/languages")
                return StubHttpMessageHandler.Json("""{"C#": 4000}""");
            if (path == "/repos/octo/hello/readme")
                throw new HttpRequestException("README unavailable");
            return StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        });
        var pageHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", "text/html"));
        var github = new GitHubService(new HttpClient(githubHandler));
        var pages = new PageMetadataService(new HttpClient(pageHandler));
        var link = Entry("https://github.com/octo/hello", "hello");
        await repo.AddLinkAsync(link, []);

        var analyzer = new FakeAnalyzer((_, _, _, _) => Task.FromResult(
            """{"summary":"Hello is a friendly greeting library.","tags":["greeting"],"category":"Developer Tools"}"""));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        var outcome = await service.AnalyzeAsync(link, Provider, new AnalysisContext("en-US", "", false, new ProxyOptions("", true)));

        Assert.True(outcome.GitHubSynced);
        Assert.NotEmpty(outcome.Warning);
        Assert.Equal(1, analyzer.Calls);
        Assert.Contains("A friendly greeting tool", analyzer.Inputs[0]);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.Done, saved!.AnalysisStatus);
        Assert.Equal("Hello is a friendly greeting library.", saved.Summary);
        Assert.Equal(1234, saved.GitHubStars);
    }

    [Fact]
    public async Task Analyze_GitHubDmca_MarksTagSkipsLlmAndSurvivesArchive()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var githubHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(
            """{"message":"Repository access blocked","block":{"reason":"dmca"}}""",
            (HttpStatusCode)451));
        var pageHandler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", "text/html"));
        var github = new GitHubService(new HttpClient(githubHandler));
        var pages = new PageMetadataService(new HttpClient(pageHandler));
        var link = new LinkRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Url = "https://github.com/Chillu1/RimWorldDecompiled",
            NormalizedUrl = "https://github.com/Chillu1/RimWorldDecompiled",
            Title = "Chillu1/RimWorldDecompiled",
            SourceBrowser = "Manual",
            Tags = ["manual-tag"],
        };
        await repo.AddLinkAsync(link, link.Tags);

        var analyzer = new FakeAnalyzer((_, _, _, _) => throw new InvalidOperationException("LLM must not be called for DMCA links"));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        var context = new AnalysisContext("zh-CN", "", FetchPageMetadata: false, new ProxyOptions("", true));

        var outcome = await service.AnalyzeAsync(link, Provider, context);

        Assert.True(outcome.Skipped);
        Assert.Equal(0, analyzer.Calls);
        Assert.Empty(pageHandler.RequestLog);

        var saved = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(saved);
        Assert.True(saved!.GitHubDmca);
        Assert.Equal(AnalysisStatus.Skipped, saved.AnalysisStatus);
        Assert.Equal(string.Empty, saved.AnalysisError);
        Assert.Contains("DMCA", saved.Tags);
        Assert.Contains("manual-tag", saved.Tags);
        Assert.Empty(await repo.GetAnalysisHistoryAsync(link.Id));

        // Archiving keeps the DMCA flag and all tags (including DMCA).
        await repo.SetArchivedAsync(link.Id, true);
        var archived = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(archived);
        Assert.True(archived!.IsArchived);
        Assert.True(archived.GitHubDmca);
        Assert.Contains("DMCA", archived.Tags);
        Assert.Contains("manual-tag", archived.Tags);

        // Trying to analyze it again still skips the LLM.
        var second = await service.AnalyzeAsync(archived, Provider, context);
        Assert.True(second.Skipped);
        Assert.Equal(0, analyzer.Calls);
    }

    [Fact]
    public async Task SyncGitHubAsync_UpdatesMetadataWithoutInvokingLlm()
    {
        using var temp = new TempDirectory();
        var (repo, github, pages, _, _) = CreateServices(temp);
        var link = Entry("https://github.com/octo/hello", "hello");
        await repo.AddLinkAsync(link, []);
        var analyzer = new FakeAnalyzer((_, _, _, _) => throw new InvalidOperationException("LLM must not be called"));
        var service = new LinkAnalysisService(repo, github, pages, analyzer);

        var message = await service.SyncGitHubAsync(link, null, chinese: false);

        Assert.Equal(string.Empty, message);
        Assert.Equal(0, analyzer.Calls);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal("A friendly greeting tool", saved!.GitHubDescription);
        Assert.Equal(1234, saved.GitHubStars);
        Assert.Equal("v1.2.3", saved.GitHubLatestReleaseTag);
        Assert.Equal("abc1234def5678", saved.GitHubLatestCommitSha);
        Assert.Equal(DateTimeOffset.Parse("2026-02-03T04:05:06Z"), saved.GitHubLatestCommitAtUtc);
        Assert.Contains("github", saved.Tags);
        Assert.Equal(AnalysisStatus.New, saved.AnalysisStatus);

        var nonRepo = Entry("https://example.com/", "Example");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SyncGitHubAsync(nonRepo, null, chinese: false));
    }
}
