using System.Net;
using Kumoa.Core.Configuration;
using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class AnalysisControlTests
{
    private sealed class CapturingAnalyzer : ILinkAnalyzer
    {
        public string? Instructions { get; private set; }
        public string? Input { get; private set; }
        public LlmProviderConfig? Provider { get; private set; }

        public Task<string> CompleteAsync(LlmProviderConfig provider, ProxyOptions proxy, string instructions, string input, CancellationToken ct = default)
        {
            Provider = provider;
            Instructions = instructions;
            Input = input;
            return Task.FromResult("""{"summary":"A useful page.","tags":["tools","web","dev"],"category":"学习资源"}""");
        }

        public Task<LlmProviderTestResult> TestAsync(LlmProviderConfig provider, ProxyOptions proxy, bool chinese, CancellationToken ct = default)
            => Task.FromResult(new LlmProviderTestResult(true, "ok", TimeSpan.FromMilliseconds(1), "OK"));
    }

    [Fact]
    public void PromptBuilder_UsesFixedCategoriesAndCustomPrompt()
    {
        var instructions = LinkAnalysisPromptBuilder.BuildInstructions(
            "zh-CN",
            ["开发工具", "学习资源", "学习资源"],
            "摘要中说明适用人群。");

        Assert.Contains("开发工具 / 学习资源", instructions);
        Assert.Contains("Never invent a new category label", instructions);
        Assert.Contains("摘要中说明适用人群。", instructions);
        Assert.Contains("Write the summary in Simplified Chinese", instructions);
        // Without a fixed list the free-form rule is used.
        var free = LinkAnalysisPromptBuilder.BuildInstructions("en-US");
        Assert.Contains("one short category label in English", free);
    }

    [Fact]
    public void ContextBudget_TrimsLongInputOnly()
    {
        Assert.Equal("short", LinkAnalysisPromptBuilder.ApplyContextBudget("short", 1000));
        Assert.Equal("short", LinkAnalysisPromptBuilder.ApplyContextBudget("short", null));

        var longInput = new string('a', 5000);
        var trimmed = LinkAnalysisPromptBuilder.ApplyContextBudget(longInput, 256); // floor: 768 chars
        Assert.Equal(769, trimmed.Length);
        Assert.EndsWith("…", trimmed);
    }

    [Fact]
    public async Task AnalyzeAsync_AppliesCustomPromptFixedCategoriesAndContextBudget()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.FromBookmark(new BookmarkEntry
        {
            Url = "https://example.com/long",
            Title = "Long page",
            Description = new string('d', 2000),
        });
        await repo.AddLinkAsync(link, []);

        var pageHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "<html><head><title>Long</title></head><body>" + string.Concat(Enumerable.Repeat("<p>Lots of text here.</p>", 80)) + "</body></html>",
                System.Text.Encoding.UTF8,
                "text/html"),
        });
        var analyzer = new CapturingAnalyzer();
        var service = new LinkAnalysisService(
            repo,
            new GitHubService(new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))),
            new PageMetadataService(new HttpClient(pageHandler)),
            analyzer);

        var provider = new LlmProviderConfig
        {
            Name = "P", BaseUrl = "http://localhost/v1", ApiKey = "k", Model = "m",
            ContextLength = 300,
        };
        var context = new AnalysisContext(
            "zh-CN", "", FetchPageMetadata: true, new ProxyOptions("", true),
            CustomPrompt: "重点说明适用人群。",
            Categories: ["开发工具", "学习资源"]);

        await service.AnalyzeAsync(link, provider, context);

        Assert.NotNull(analyzer.Instructions);
        Assert.Contains("开发工具 / 学习资源", analyzer.Instructions);
        Assert.Contains("重点说明适用人群。", analyzer.Instructions);
        Assert.NotNull(analyzer.Input);
        Assert.True(analyzer.Input!.Length <= 901, $"Input length was {analyzer.Input.Length}");
        Assert.EndsWith("…", analyzer.Input);
        Assert.Same(provider, analyzer.Provider);
    }

    [Fact]
    public void SettingsStore_RoundTripsAnalysisPreferencesAndProviderControls()
    {
        using var temp = new TempDirectory();
        var store = new SettingsStore(new AppPaths(temp.Path));
        var settings = new SettingsModel
        {
            ActiveProviderId = "p1",
            CustomAnalysisPrompt = "重点说明适用人群。",
            AnalysisCategories = [" 开发工具 ", "学习资源", "开发工具", ""],
        };
        store.SaveSettings(settings);
        store.SaveProviders(new ProviderStore
        {
            Providers =
            [
                new LlmProviderConfig
                {
                    Id = "p1", Name = "P", BaseUrl = "http://localhost/v1", ApiKey = "k", Model = "m",
                    Temperature = 0.3, ContextLength = 8192, Concurrency = 5,
                },
            ],
        });

        var loadedSettings = store.LoadSettings();
        Assert.Equal("重点说明适用人群。", loadedSettings.CustomAnalysisPrompt);
        Assert.Equal(["开发工具", "学习资源"], loadedSettings.AnalysisCategories);

        var provider = Assert.Single(store.LoadProviders().Providers);
        Assert.Equal(0.3, provider.Temperature);
        Assert.Equal(8192, provider.ContextLength);
        Assert.Equal(5, provider.Concurrency);
        var clone = provider.Clone();
        Assert.Equal(0.3, clone.Temperature);
        Assert.Equal(8192, clone.ContextLength);
        Assert.Equal(5, clone.Concurrency);
    }
}
