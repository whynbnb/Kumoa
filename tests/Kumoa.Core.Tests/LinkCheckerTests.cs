using System.Net;
using Kumoa.Core.Models;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class LinkCheckerTests
{
    private static LinkCheckerService Create(StubHttpMessageHandler handler)
        => new(new HttpClient(handler));

    [Fact]
    public async Task Check_UsesHead_AndClassifiesStatusCodes()
    {
        var okHandler = new StubHttpMessageHandler(req => new HttpResponseMessage(HttpStatusCode.OK));
        var ok = await Create(okHandler).CheckAsync("https://example.com/ok");
        Assert.Equal(LinkHealthStatus.Ok, ok.Status);
        Assert.Equal(200, ok.HttpStatusCode);
        Assert.Equal("HEAD", Assert.Single(okHandler.Requests).Method.Method);

        var notFound = await Create(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))
            .CheckAsync("https://example.com/missing");
        Assert.Equal(LinkHealthStatus.Broken, notFound.Status);
        Assert.Equal(404, notFound.HttpStatusCode);
        Assert.Equal("HTTP 404", notFound.Error);

        var serverError = await Create(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)))
            .CheckAsync("https://example.com/error");
        Assert.Equal(LinkHealthStatus.Broken, serverError.Status);
        Assert.Equal(500, serverError.HttpStatusCode);

        var restricted = await Create(new StubHttpMessageHandler(req =>
                req.Method == HttpMethod.Head
                    ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    : new HttpResponseMessage(HttpStatusCode.OK)))
            .CheckAsync("https://example.com/private");
        Assert.Equal(LinkHealthStatus.Restricted, restricted.Status);
        Assert.Equal(401, restricted.HttpStatusCode);
    }

    [Fact]
    public async Task Check_FallsBackToGet_WhenServerRejectsHead()
    {
        var handler = new StubHttpMessageHandler(req => req.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
            : new HttpResponseMessage(HttpStatusCode.OK));
        var result = await Create(handler).CheckAsync("https://example.com/head-blocked");
        Assert.Equal(LinkHealthStatus.Ok, result.Status);
        Assert.Equal([ "HEAD", "GET" ], handler.Requests.Select(r => r.Method.Method).ToArray());

        var forbidden = new StubHttpMessageHandler(req => req.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : new HttpResponseMessage(HttpStatusCode.Forbidden));
        var restricted = await Create(forbidden).CheckAsync("https://example.com/blocked");
        Assert.Equal(LinkHealthStatus.Restricted, restricted.Status);
        Assert.Equal(403, restricted.HttpStatusCode);
        Assert.Equal(2, forbidden.Requests.Count);
    }

    [Fact]
    public async Task Check_NetworkFailureAndInvalidUrl_AreReportedAsBroken()
    {
        var failing = new StubHttpMessageHandler(_ => throw new HttpRequestException("Name or service not known"));
        var broken = await Create(failing).CheckAsync("https://nonexistent.invalid/");
        Assert.Equal(LinkHealthStatus.Broken, broken.Status);
        Assert.Equal(0, broken.HttpStatusCode);
        Assert.Contains("Name or service not known", broken.Error);

        var invalid = await Create(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)))
            .CheckAsync("not a url");
        Assert.Equal(LinkHealthStatus.Broken, invalid.Status);
        Assert.Equal("invalid-url", invalid.Error);
    }

    [Fact]
    public async Task Repository_PersistsLinkHealthFields()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var link = LinkFactory.CreateManual("https://example.com/a", "A", "", "", []);
        await repo.AddLinkAsync(link, []);
        Assert.Equal(LinkHealthStatus.Unknown, (await repo.GetLinkAsync(link.Id))!.LinkHealth);

        var at = DateTimeOffset.UtcNow;
        await repo.UpdateLinkCheckAsync(link.Id, LinkHealthStatus.Broken, 404, "HTTP 404", at);
        var saved = (await repo.GetLinkAsync(link.Id))!;
        Assert.Equal(LinkHealthStatus.Broken, saved.LinkHealth);
        Assert.Equal(404, saved.LinkHealthHttpStatus);
        Assert.Equal("HTTP 404", saved.LinkHealthError);
        Assert.NotNull(saved.LinkHealthCheckedAtUtc);
        Assert.Equal(at, saved.LinkHealthCheckedAtUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(LinkHealthStatus.Broken, saved.Clone().LinkHealth);

        await repo.UpdateLinkCheckAsync(link.Id, LinkHealthStatus.Ok, 200, "", DateTimeOffset.UtcNow);
        var fixedLink = (await repo.GetLinksAsync()).Single();
        Assert.Equal(LinkHealthStatus.Ok, fixedLink.LinkHealth);
        Assert.Equal(string.Empty, fixedLink.LinkHealthError);

        // Soft delete and restore round-trips the check result.
        await repo.DeleteLinksAsync([link.Id]);
        Assert.Equal(LinkHealthStatus.Ok, (await repo.GetDeletedLinksAsync()).Single().LinkHealth);
        await repo.RestoreLinksAsync([link.Id]);
        Assert.Equal(LinkHealthStatus.Ok, (await repo.GetLinkAsync(link.Id))!.LinkHealth);
    }
}
