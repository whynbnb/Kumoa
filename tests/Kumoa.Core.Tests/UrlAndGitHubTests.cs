using Kumoa.Core.Utilities;

namespace Kumoa.Core.Tests;

public class UrlAndGitHubTests
{
    [Theory]
    [InlineData("HTTPS://Example.COM:443/Path/?a=1#frag", "https://example.com/Path?a=1")]
    [InlineData("https://example.com/", "https://example.com")]
    [InlineData("http://example.com:8080/docs/", "http://example.com:8080/docs")]
    [InlineData("https://example.com/docs/?x=1", "https://example.com/docs?x=1")]
    [InlineData("  https://example.com/a//b  ", "https://example.com/a//b")]
    public void TryNormalize_ProducesStableDeduplicationKeys(string raw, string expected)
    {
        Assert.True(UrlNormalizer.TryNormalize(raw, out var normalized, out var uri));
        Assert.Equal(expected, normalized);
        Assert.NotNull(uri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/file")]
    [InlineData("file:///tmp/test.html")]
    [InlineData("chrome://bookmarks")]
    public void TryNormalize_RejectsNonHttpUrls(string raw)
    {
        Assert.False(UrlNormalizer.TryNormalize(raw, out var normalized, out _));
        Assert.Equal(string.Empty, normalized);
    }

    [Theory]
    [InlineData("https://www.example.com/path", "example.com")]
    [InlineData("https://sub.example.com/", "sub.example.com")]
    [InlineData("nonsense", "")]
    public void GetDomain_StripsWwwAndFallsBackGracefully(string raw, string expected)
        => Assert.Equal(expected, UrlNormalizer.GetDomain(raw));

    [Theory]
    [InlineData("https://github.com/microsoft/agent-framework", "microsoft", "agent-framework")]
    [InlineData("https://www.github.com/AvaloniaUI/Avalonia/issues/123", "AvaloniaUI", "Avalonia")]
    [InlineData("https://github.com/dotnet/runtime.git", "dotnet", "runtime")]
    [InlineData("https://github.com/dotnet/aspnetcore/tree/main/src", "dotnet", "aspnetcore")]
    public void GitHubUrl_ParsesRepositoriesFromCommonLinkShapes(string url, string owner, string repo)
    {
        Assert.True(GitHubUrl.TryParseRepo(url, out var actualOwner, out var actualRepo));
        Assert.Equal(owner, actualOwner);
        Assert.Equal(repo, actualRepo);
    }

    [Theory]
    [InlineData("https://github.com/features/actions")]
    [InlineData("https://github.com/settings/profile")]
    [InlineData("https://github.com/orgs/dotnet/repositories")]
    [InlineData("https://github.com/topics/avalonia")]
    [InlineData("https://github.com/microsoft")]
    [InlineData("https://gitlab.com/microsoft/agent-framework")]
    [InlineData("https://github.com/bad_owner/repo")]
    [InlineData("not-a-url")]
    public void GitHubUrl_RejectsNonRepositoryPages(string url)
    {
        Assert.False(GitHubUrl.TryParseRepo(url, out _, out _));
    }
}
