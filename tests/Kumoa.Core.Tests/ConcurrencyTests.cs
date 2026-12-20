using System.Net;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Tests;

public class AsyncConcurrencyGateTests
{
    [Fact]
    public async Task WaitAsync_EnforcesConfiguredConcurrencyLimit()
    {
        using var gate = new GateFixture(new AsyncConcurrencyGate(2));
        var sync = new object();
        var active = 0;
        var maxActive = 0;

        var tasks = Enumerable.Range(0, 8).Select(async _ =>
        {
            await gate.Instance.WaitAsync();
            try
            {
                lock (sync)
                {
                    active++;
                    if (active > maxActive)
                        maxActive = active;
                }
                await Task.Delay(15);
            }
            finally
            {
                lock (sync)
                    active--;
                gate.Instance.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);

        Assert.Equal(2, maxActive);
    }

    [Fact]
    public async Task SetLimit_RaisesCapacityForWaitingCallers()
    {
        var concurrency = new AsyncConcurrencyGate(1);
        await concurrency.WaitAsync();
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = Task.Run(async () =>
        {
            await concurrency.WaitAsync();
            secondEntered.TrySetResult();
            concurrency.Release();
        });

        await Task.Delay(30);
        Assert.False(secondEntered.Task.IsCompleted);

        concurrency.SetLimit(2);
        await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await second;
        concurrency.Release();
    }

    [Fact]
    public async Task WaitAsync_CancelledWaiterDoesNotConsumeSlot()
    {
        var concurrency = new AsyncConcurrencyGate(1);
        await concurrency.WaitAsync();

        using var cts = new CancellationTokenSource();
        var canceled = concurrency.WaitAsync(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);

        var nextEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = Task.Run(async () =>
        {
            await concurrency.WaitAsync();
            nextEntered.TrySetResult();
            concurrency.Release();
        });

        concurrency.Release();
        await nextEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await next;
    }

    [Fact]
    public async Task GitHubService_SetConcurrencyAllowsParallelRequests()
    {
        const string repoJson = """
            {
              "name": "hello", "full_name": "octo/hello", "description": "",
              "stargazers_count": 1, "forks_count": 0, "language": "C#",
              "topics": [], "license": null, "homepage": null, "default_branch": "main",
              "html_url": "https://github.com/octo/hello", "archived": false,
              "owner": { "login": "octo" }
            }
            """;
        var sync = new object();
        var active = 0;
        var maxActive = 0;
        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/languages", StringComparison.Ordinal))
                return StubHttpMessageHandler.Json("{}");
            lock (sync)
            {
                active++;
                if (active > maxActive)
                    maxActive = active;
            }
            try
            {
                await Task.Delay(25, ct);
            }
            finally
            {
                lock (sync)
                    active--;
            }
            return StubHttpMessageHandler.Json(repoJson);
        });
        var service = new GitHubService(new HttpClient(handler));
        service.SetConcurrency(2);

        await Task.WhenAll(
            service.GetRepositoryAsync("octo", "hello", null),
            service.GetRepositoryAsync("octo", "hello", null));

        Assert.Equal(2, maxActive);
    }

    private sealed class GateFixture : IDisposable
    {
        public GateFixture(AsyncConcurrencyGate instance) => Instance = instance;
        public AsyncConcurrencyGate Instance { get; }
        public void Dispose() { }
    }
}

public class AnalysisConcurrencyTests
{
    private sealed class StubAnalyzer : ILinkAnalyzer
    {
        private readonly Func<string, string, CancellationToken, Task<string>> _complete;

        public StubAnalyzer(Func<string, string, CancellationToken, Task<string>> complete) => _complete = complete;

        public Task<string> CompleteAsync(LlmProviderConfig provider, ProxyOptions proxy, string instructions, string input, CancellationToken ct = default)
            => _complete(instructions, input, ct);

        public Task<LlmProviderTestResult> TestAsync(LlmProviderConfig provider, ProxyOptions proxy, bool chinese, CancellationToken ct = default)
            => Task.FromResult(new LlmProviderTestResult(true, "ok", TimeSpan.FromMilliseconds(5), "OK"));
    }

    private static LlmProviderConfig Provider => new() { Name = "Fake", BaseUrl = "http://localhost:1/v1", ApiKey = "secret-key", Model = "fake-model" };

    [Fact]
    public async Task AnalyzeAsync_AiConcurrencySettingLimitsConcurrentLlmCalls()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var github = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound))));
        var pages = new PageMetadataService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", "text/html"))));
        var links = new List<LinkRecord>();
        for (var i = 0; i < 5; i++)
        {
            var link = LinkFactory.FromBookmark(new BookmarkEntry
            {
                Url = $"https://example.com/article-{i}",
                Title = $"Article {i}",
                SourceBrowser = "Chromium",
            });
            await repo.AddLinkAsync(link, []);
            links.Add(link);
        }

        var sync = new object();
        var active = 0;
        var maxActive = 0;
        var analyzer = new StubAnalyzer(async (_, _, ct) =>
        {
            lock (sync)
            {
                active++;
                if (active > maxActive)
                    maxActive = active;
            }
            try
            {
                await Task.Delay(25, ct);
            }
            finally
            {
                lock (sync)
                    active--;
            }
            return """{"summary":"A helpful article.","tags":["article"],"category":"Learning"}""";
        });
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        service.SetAiConcurrency(2);
        var context = new AnalysisContext("en-US", "", false, new ProxyOptions("", true));

        var outcomes = await Task.WhenAll(links.Select(link => service.AnalyzeAsync(link, Provider, context)));

        Assert.All(outcomes, outcome => Assert.Equal("A helpful article.", outcome.Summary));
        Assert.Equal(2, maxActive);
    }

    [Fact]
    public async Task AnalyzeAsync_CancellationIsPromptEvenWhenAnalyzerIgnoresToken()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.FromBookmark(new BookmarkEntry
        {
            Url = "https://example.com/article",
            Title = "Article",
            SourceBrowser = "Chromium",
        });
        await repo.AddLinkAsync(link, []);

        var github = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound))));
        var pages = new PageMetadataService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", "text/html"))));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new StubAnalyzer((_, _, _) =>
        {
            entered.TrySetResult();
            return never.Task;
        });
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        using var cts = new CancellationTokenSource();
        var context = new AnalysisContext("en-US", "", false, new ProxyOptions("", true));

        var run = service.AnalyzeAsync(link, Provider, context, cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.New, saved!.AnalysisStatus);
    }

    [Fact]
    public async Task AnalyzeAsync_CancellationRestoresPreviousStatusAndError()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.FromBookmark(new BookmarkEntry
        {
            Url = "https://example.com/article",
            Title = "Article",
            SourceBrowser = "Chromium",
        });
        await repo.AddLinkAsync(link, []);
        await repo.SetAnalysisStateAsync(link.Id, AnalysisStatus.Failed, "previous failure");
        var loaded = await repo.GetLinkAsync(link.Id);

        var github = new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound))));
        var pages = new PageMetadataService(new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", "text/html"))));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new StubAnalyzer(async (_, _, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return "{}";
        });
        var service = new LinkAnalysisService(repo, github, pages, analyzer);
        using var cts = new CancellationTokenSource();
        var context = new AnalysisContext("en-US", "", false, new ProxyOptions("", true));

        var run = service.AnalyzeAsync(loaded!, Provider, context, cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        var saved = await repo.GetLinkAsync(link.Id);
        Assert.Equal(AnalysisStatus.Failed, saved!.AnalysisStatus);
        Assert.Equal("previous failure", saved.AnalysisError);
    }
}
