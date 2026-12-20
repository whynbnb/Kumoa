using System.Net;
using System.Text;
using Kumoa.Core.Models;
using Kumoa.Core.Services;

namespace Kumoa.Core.Tests;

public class PageFallbackTests
{
    private sealed class FakeRenderer : IBrowserPageRenderer
    {
        private readonly Func<Uri, string?> _handler;

        public FakeRenderer(Func<Uri, string?> handler)
        {
            _handler = handler;
        }

        public List<Uri> Calls { get; } = [];

        public Task<string?> RenderHtmlAsync(Uri uri, CancellationToken ct = default)
        {
            Calls.Add(uri);
            return Task.FromResult(_handler(uri));
        }
    }

    private const string AnubisHtml = """
        <!doctype html><html><head><title>Making sure you&#39;re not a bot!</title></head>
        <body><main><h1>Making sure you&#39;re not a bot!</h1><p id="status">Loading...</p></main>
        <script id="anubis_version" type="application/json">"1.27.0"</script>
        <script id="anubis_challenge" type="application/json">{"challenge":{}}</script></body></html>
        """;

    private const string CloudflareHtml = """
        <!doctype html><html><head><title>Just a moment...</title></head>
        <body><div id="challenge-stage">Checking your browser before accessing example.com</div>
        <script src="/cdn-cgi/challenge-platform/h/b/orchestrate/chl_page/v1"></script></body></html>
        """;

    private const string RealHtml = """
        <html><head><title>Loong 1-2-3</title><meta name="description" content="LoongArch compatibility data"><meta property="og:site_name" content="Loong"></head>
        <body><main><h1>Loong 1-2-3</h1><p>Compatibility database for LoongArch hardware and software.</p></main></body></html>
        """;

    [Fact]
    public void LooksLikeChallengeHtml_DetectsAnubisCloudflareAndJavaScriptShells()
    {
        Assert.True(PageMetadataService.LooksLikeChallengeHtml(AnubisHtml));
        Assert.True(PageMetadataService.LooksLikeChallengeHtml(CloudflareHtml));
        Assert.False(PageMetadataService.LooksLikeChallengeHtml(RealHtml));

        var shell = "<html><head><title>App</title></head><body><div id=\"root\"></div><script src=\"app.js\"></script></body></html>";
        var shellMeta = PageMetadataService.Extract(shell);
        Assert.False(PageMetadataService.LooksLikeChallengeHtml(shell, shellMeta));
        Assert.False(PageMetadataService.HasUsableContent(shellMeta));
        Assert.True(PageMetadataService.HasUsableContent(PageMetadataService.Extract(RealHtml)));
    }

    [Fact]
    public async Task FetchAsync_ChallengePageIsNotReturnedWhenFallbackDisabled()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AnubisHtml, Encoding.UTF8, "text/html"),
        });
        var renderer = new FakeRenderer(_ => RealHtml);
        var service = new PageMetadataService(new HttpClient(handler), renderer);

        var page = await service.FetchAsync(new Uri("https://loong123.cn/"));

        Assert.Null(page);
        Assert.Empty(renderer.Calls);
    }

    [Fact]
    public async Task FetchAsync_UsesBrowserFallbackForChallengeAndForbiddenResponses()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/forbidden")
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (request.RequestUri.AbsolutePath == "/missing")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(AnubisHtml, Encoding.UTF8, "text/html"),
            };
        });
        var renderer = new FakeRenderer(_ => RealHtml);
        var service = new PageMetadataService(new HttpClient(handler), renderer);

        var challengePage = await service.FetchAsync(new Uri("https://example.com/challenge"), allowBrowserFallback: true);
        Assert.NotNull(challengePage);
        Assert.Equal("Loong 1-2-3", challengePage!.Title);
        Assert.Equal(PageFetchMethods.Cdp, challengePage.FetchMethod);
        Assert.Equal("LoongArch compatibility data", challengePage.Description);
        Assert.Contains("Compatibility database", challengePage.Excerpt);
        Assert.DoesNotContain("not a bot", challengePage.Excerpt);

        var forbiddenPage = await service.FetchAsync(new Uri("https://example.com/forbidden"), allowBrowserFallback: true);
        Assert.NotNull(forbiddenPage);
        Assert.Equal("Loong 1-2-3", forbiddenPage!.Title);
        Assert.Equal(PageFetchMethods.Cdp, forbiddenPage.FetchMethod);
        Assert.Equal(2, renderer.Calls.Count);

        var missingPage = await service.FetchAsync(new Uri("https://example.com/missing"), allowBrowserFallback: true);
        Assert.Null(missingPage);
        Assert.Equal(2, renderer.Calls.Count);
    }

    [Fact]
    public async Task FetchAsync_FallsBackForJavaScriptShellButKeepsSparsePageWhenRendererFails()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><head><title>App</title></head><body><div id=\"root\"></div></body></html>", Encoding.UTF8, "text/html"),
        });
        var renderer = new FakeRenderer(_ => RealHtml);
        var service = new PageMetadataService(new HttpClient(handler), renderer);

        var rendered = await service.FetchAsync(new Uri("https://spa.example.com/"), allowBrowserFallback: true);
        Assert.NotNull(rendered);
        Assert.Equal("Loong 1-2-3", rendered!.Title);
        Assert.Equal(PageFetchMethods.Cdp, rendered.FetchMethod);
        Assert.Single(renderer.Calls);

        var failingRenderer = new FakeRenderer(_ => null);
        var fallbackFailed = new PageMetadataService(new HttpClient(handler), failingRenderer);
        var sparse = await fallbackFailed.FetchAsync(new Uri("https://spa.example.com/"), allowBrowserFallback: true);
        Assert.NotNull(sparse);
        Assert.Equal("App", sparse!.Title);
        Assert.Equal(PageFetchMethods.Http, sparse.FetchMethod);
    }

    private sealed class FutureRenderer : IBrowserPageRenderer
    {
        public string FetchMethod => "Future-Render";

        public Task<string?> RenderHtmlAsync(Uri uri, CancellationToken ct = default)
            => Task.FromResult<string?>(RealHtml);
    }

    [Fact]
    public async Task FetchAsync_RecordsRendererMethodAndKeepsFutureMethodIds()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AnubisHtml, Encoding.UTF8, "text/html"),
        });
        var service = new PageMetadataService(new HttpClient(handler), new FutureRenderer());

        var page = await service.FetchAsync(new Uri("https://future.example.com/"), allowBrowserFallback: true);

        Assert.NotNull(page);
        Assert.Equal("future-render", page!.FetchMethod);
    }

    [Fact]
    public void PageFetchMethods_NormalizeLegacyAndUnknownValues()
    {
        Assert.Equal("http", PageFetchMethods.Normalize(null));
        Assert.Equal("http", PageFetchMethods.Normalize("  "));
        Assert.Equal("cdp", PageFetchMethods.Normalize(" CDP "));
        Assert.Equal("future-method", PageFetchMethods.Normalize("Future-Method"));
    }

    [Fact]
    public async Task FetchAsync_ChallengePageStaysHiddenWhenRendererReturnsChallengeAgain()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(CloudflareHtml, Encoding.UTF8, "text/html"),
        });
        var renderer = new FakeRenderer(_ => CloudflareHtml);
        var service = new PageMetadataService(new HttpClient(handler), renderer);

        var page = await service.FetchAsync(new Uri("https://blocked.example.com/"), allowBrowserFallback: true);

        Assert.Null(page);
        Assert.Single(renderer.Calls);
    }
}
