using System.Net;
using System.Text;
using Kumoa.Core.Models;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class OfflineContentTests
{
    [Fact]
    public void Extract_ProducesReadableArticleContentWithoutScriptsOrNavigation()
    {
        const string html = """
            <html><head><title>Article title</title><meta name="description" content="Short description"></head>
            <body>
              <nav>Home About Contact</nav>
              <article>
                <h1>Article title</h1>
                <p>First paragraph with <b>useful</b> details.</p>
                <script>tracker()</script>
                <p>Second paragraph explains more.</p>
              </article>
              <footer>Copyright footer</footer>
            </body></html>
            """;

        var metadata = PageMetadataService.Extract(html);

        Assert.Equal("Article title", metadata.Title);
        Assert.Equal("Short description", metadata.Description);
        Assert.Contains("First paragraph with useful details.", metadata.Content);
        Assert.Contains("Second paragraph explains more.", metadata.Content);
        Assert.DoesNotContain("tracker", metadata.Content);
        Assert.DoesNotContain("Home About Contact", metadata.Content);
        Assert.DoesNotContain("Copyright footer", metadata.Content);
    }

    [Fact]
    public void Extract_FallsBackToMain_ThenWholeBody_WhenNoArticleExists()
    {
        const string htmlWithMain = """
            <html><body><header>Site header</header><main><p>Main content paragraph.</p><p>Another main line.</p></main></body></html>
            """;
        var main = PageMetadataService.Extract(htmlWithMain);
        Assert.Contains("Main content paragraph.", main.Content);
        Assert.DoesNotContain("Site header", main.Content);

        const string plainHtml = "<html><body><p>Just a body paragraph that is long enough to be kept.</p></body></html>";
        var plain = PageMetadataService.Extract(plainHtml);
        Assert.Contains("Just a body paragraph", plain.Content);
    }

    [Fact]
    public async Task FetchAsync_CapturesContentAndSnapshotsPersistIt()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://example.com/page", "Page", "", "", []);
        await repo.AddLinkAsync(link, []);

        var html = "<html><head><title>Long read</title></head><body><article><p>" +
                   string.Join("</p><p>", Enumerable.Range(1, 40).Select(i => $"Paragraph {i} with plenty of readable content for offline reading.")) +
                   "</p></article></body></html>";
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html"),
        });
        var pages = new PageMetadataService(new HttpClient(handler));
        var page = await pages.FetchAsync(new Uri("https://example.com/page"));
        Assert.NotNull(page);
        Assert.Contains("Paragraph 40 with plenty of readable content", page!.Content);
        Assert.True(page.Content.Length > page.Excerpt.Length);

        var snapshotId = await repo.AddPageSnapshotAsync(link.Id, link.Url, page);
        Assert.Equal(PageFetchMethods.Http, page.FetchMethod);
        var snapshots = await repo.GetPageSnapshotsAsync(link.Id);
        var snapshot = Assert.Single(snapshots);
        Assert.Equal(snapshotId, snapshot.Id);
        Assert.Contains("Paragraph 1 with plenty of readable content", snapshot.Content);
        Assert.Equal(page.Excerpt, snapshot.Excerpt);
        Assert.Equal(PageFetchMethods.Http, snapshot.FetchMethod);

        // Older snapshots without content still read back as an empty string.
        var legacy = await repo.AddPageSnapshotAsync(link.Id, link.Url, new PageMetadata("Old", "desc", "site", "excerpt"));
        var cdpId = await repo.AddPageSnapshotAsync(link.Id, link.Url, page with { FetchMethod = PageFetchMethods.Cdp });
        var futureId = await repo.AddPageSnapshotAsync(link.Id, link.Url, page with { FetchMethod = "Future-Method" });
        var all = await repo.GetPageSnapshotsAsync(link.Id);
        Assert.Equal(string.Empty, all.Single(s => s.Id == legacy).Content);
        Assert.Equal([futureId, cdpId, legacy, snapshotId], all.Select(s => s.Id).ToArray());
        Assert.Equal(PageFetchMethods.Http, all.Single(s => s.Id == legacy).FetchMethod);
        Assert.Equal(PageFetchMethods.Cdp, all.Single(s => s.Id == cdpId).FetchMethod);
        Assert.Equal("future-method", all.Single(s => s.Id == futureId).FetchMethod);

        // Rows written before the FetchMethod column existed contain NULL and load as legacy HTTP snapshots.
        repo.Orm.Update<PageSnapshotEntity>()
            .Set(p => p.FetchMethod, (string?)null)
            .Where(p => p.Id == cdpId)
            .ExecuteAffrows();
        var reloaded = await repo.GetPageSnapshotsAsync(link.Id);
        Assert.Equal(PageFetchMethods.Http, reloaded.Single(s => s.Id == cdpId).FetchMethod);
    }
}
