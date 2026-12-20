using Kumoa.Core.Models;
using Kumoa.Core.Storage;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Tests;

public class LinkCleanupTests
{
    [Theory]
    [InlineData("https://www.bilibili.com/?spm_id_from=333.881.0.0", "https://www.bilibili.com")]
    [InlineData("https://example.com/article?utm_source=newsletter&utm_medium=email&id=42", "https://example.com/article?id=42")]
    [InlineData("https://example.com/page?utm_campaign=x&fbclid=abc#top", "https://example.com/page#top")]
    [InlineData("https://example.com/page?a=1&spm_id_from=333.1007&b=2", "https://example.com/page?a=1&b=2")]
    public void QuickCleanup_RemovesTrackingParameters(string input, string expected)
    {
        Assert.True(LinkCleaner.TryCleanUrl(input, LinkCleanupPresets.Quick, out var cleaned));
        Assert.Equal(expected, cleaned);
    }

    [Theory]
    [InlineData("https://github.com/wtdcode/CelesteExtractor/tree/master/CelesteExtractor", "https://github.com/wtdcode/CelesteExtractor")]
    [InlineData("https://github.com/wtdcode/CelesteExtractor/blob/main/README.md", "https://github.com/wtdcode/CelesteExtractor")]
    [InlineData("http://www.github.com/wtdcode/CelesteExtractor/issues/12?utm_source=x", "https://github.com/wtdcode/CelesteExtractor")]
    [InlineData("https://github.com/wtdcode/CelesteExtractor.git", "https://github.com/wtdcode/CelesteExtractor")]
    [InlineData("https://github.com/wtdcode/CelesteExtractor/", "https://github.com/wtdcode/CelesteExtractor")]
    public void GitHubRepositorySubpages_AreCollapsedToRepositoryRoot(string input, string expected)
    {
        Assert.True(LinkCleaner.TryCleanUrl(input, LinkCleanupPresets.Quick, out var cleaned));
        Assert.Equal(expected, cleaned);
    }

    [Fact]
    public void GitHubCleanup_LeavesNonRepositoryPagesUntouched()
    {
        const string url = "https://github.com/explore?utm_source=x";
        Assert.True(LinkCleaner.TryCleanUrl(url, LinkCleanupPresets.Quick, out var cleaned));
        Assert.Equal("https://github.com/explore", cleaned);
    }

    [Fact]
    public void DeepRules_CanRemoveFragmentsAndNormalizeSchemeHost()
    {
        const string url = "http://www.Example.com/docs/?utm_source=x&ref=home&lang=en#intro";

        Assert.True(LinkCleaner.TryCleanUrl(url, LinkCleanupPresets.Standard, out var standard));
        Assert.Equal("http://www.example.com/docs/?ref=home&lang=en", standard);

        Assert.True(LinkCleaner.TryCleanUrl(url, LinkCleanupPresets.Aggressive, out var aggressive));
        Assert.Equal("https://example.com/docs/?lang=en", aggressive);

        Assert.True(LinkCleaner.TryCleanUrl(
            "https://example.com/docs?ref=abc&id=1",
            LinkCleanupRules.RemoveAggressiveTrackingParameters,
            out var aggressiveOnly));
        Assert.Equal("https://example.com/docs?id=1", aggressiveOnly);

        Assert.True(LinkCleaner.TryCleanUrl(url, LinkCleanupRules.None, out var unchanged));
        Assert.Equal(url, unchanged);
    }

    [Fact]
    public async Task RepositoryCleanup_IsManualAndUpdatesUrlMetadata()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var bilibili = LinkFactory.CreateManual(
            "https://www.bilibili.com/?spm_id_from=333.881.0.0", "Bilibili", "", "", []);
        var github = LinkFactory.CreateManual(
            "https://github.com/wtdcode/CelesteExtractor/tree/master/CelesteExtractor", "Celeste", "", "", []);
        await repo.AddLinkAsync(bilibili, []);
        await repo.AddLinkAsync(github, []);

        // Adding a link never rewrites its URL automatically.
        var before = await repo.GetLinksAsync();
        Assert.Contains(before, l => l.Url.Contains("spm_id_from", StringComparison.Ordinal));
        Assert.Contains(before, l => l.Url.Contains("/tree/master/", StringComparison.Ordinal));

        var preview = await repo.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick);
        Assert.Equal(2, preview.TotalCount);
        Assert.Equal(2, preview.UpdateCount);
        Assert.Equal(0, preview.ConflictCount);

        var result = await repo.ApplyLinkCleanupAsync(LinkCleanupPresets.Quick);
        Assert.Equal(2, result.Updated);
        Assert.Equal(0, result.SkippedConflicts);

        var after = await repo.GetLinksAsync();
        var cleanedBilibili = Assert.Single(after, l => l.Id == bilibili.Id);
        Assert.Equal("https://www.bilibili.com", cleanedBilibili.Url);
        Assert.Equal("https://www.bilibili.com", cleanedBilibili.NormalizedUrl);
        Assert.Equal("bilibili.com", cleanedBilibili.Domain);

        var cleanedGithub = Assert.Single(after, l => l.Id == github.Id);
        Assert.Equal("https://github.com/wtdcode/CelesteExtractor", cleanedGithub.Url);
        Assert.Equal("https://github.com/wtdcode/CelesteExtractor", cleanedGithub.NormalizedUrl);
        Assert.True(cleanedGithub.IsGitHub);
        Assert.Equal("wtdcode", cleanedGithub.GitHubOwner);
        Assert.Equal("CelesteExtractor", cleanedGithub.GitHubRepo);
        Assert.Equal("wtdcode/CelesteExtractor", cleanedGithub.Title);

        // Running it again finds nothing to change.
        var second = await repo.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick);
        Assert.False(second.HasChanges);
    }

    [Fact]
    public async Task RepositoryCleanup_SkipsLinksWhoseCleanedUrlConflictsWithAnotherLink()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var tracked = LinkFactory.CreateManual("https://example.com/page?utm_source=feed", "Tracked", "", "", []);
        var existing = LinkFactory.CreateManual("https://example.com/page", "Existing", "", "", []);
        var other = LinkFactory.CreateManual("https://example.org/x?utm_medium=mail", "Other", "", "", []);
        await repo.AddLinkAsync(tracked, []);
        await repo.AddLinkAsync(existing, []);
        await repo.AddLinkAsync(other, []);

        var preview = await repo.PreviewLinkCleanupAsync(LinkCleanupRules.RemoveTrackingParameters);
        Assert.Equal(2, preview.TotalCount);
        Assert.Equal(1, preview.UpdateCount);
        Assert.Equal(1, preview.ConflictCount);
        Assert.True(preview.Changes.Single(c => c.LinkId == tracked.Id).Conflict);
        var anomaly = Assert.Single(preview.Anomalies);
        Assert.Equal(tracked.Id, anomaly.LinkId);
        Assert.Equal(LinkCleanupIssueKind.Conflict, anomaly.Kind);
        Assert.Equal("https://example.com/page", anomaly.NewUrl);

        var result = await repo.ApplyLinkCleanupAsync(LinkCleanupRules.RemoveTrackingParameters);
        Assert.Equal(1, result.Updated);
        Assert.Equal(1, result.SkippedConflicts);

        var links = await repo.GetLinksAsync();
        Assert.Equal("https://example.com/page?utm_source=feed", Assert.Single(links, l => l.Id == tracked.Id).Url);
        Assert.Equal("https://example.org/x", Assert.Single(links, l => l.Id == other.Id).Url);
        Assert.Equal("https://example.com/page", Assert.Single(links, l => l.Id == existing.Id).Url);
    }

    [Fact]
    public async Task SingleLinkCleanup_OnlyTouchesSelectedLink_AndCanBeUndone()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var selected = LinkFactory.CreateManual(
            "https://www.bilibili.com/?spm_id_from=333.881.0.0", "Selected", "", "", []);
        var other = LinkFactory.CreateManual(
            "https://example.com/page?utm_source=feed", "Other", "", "", []);
        await repo.AddLinkAsync(selected, []);
        await repo.AddLinkAsync(other, []);

        var preview = await repo.PreviewLinkCleanupForLinkAsync(selected.Id, LinkCleanupPresets.Quick);
        var change = Assert.Single(preview.Changes);
        Assert.Equal("https://www.bilibili.com", change.NewUrl);
        Assert.False(change.Conflict);

        var result = await repo.ApplyLinkCleanupForLinkAsync(selected.Id, LinkCleanupPresets.Quick);
        Assert.Equal(1, result.Updated);
        Assert.Equal(0, result.SkippedConflicts);

        var links = await repo.GetLinksAsync();
        Assert.Equal("https://www.bilibili.com", Assert.Single(links, l => l.Id == selected.Id).Url);
        Assert.Equal("https://example.com/page?utm_source=feed", Assert.Single(links, l => l.Id == other.Id).Url);

        // Undo restores the original URL and normalization fields.
        Assert.True(await repo.SetLinkUrlAsync(selected.Id, change.OldUrl));
        var restored = await repo.GetLinkAsync(selected.Id);
        Assert.NotNull(restored);
        Assert.Equal("https://www.bilibili.com/?spm_id_from=333.881.0.0", restored!.Url);
        Assert.Contains("spm_id_from", restored.NormalizedUrl);
    }

    [Fact]
    public async Task SingleLinkCleanup_ReportsConflictWithExistingLink()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var tracked = LinkFactory.CreateManual("https://example.com/page?utm_source=x", "Tracked", "", "", []);
        var existing = LinkFactory.CreateManual("https://example.com/page", "Existing", "", "", []);
        await repo.AddLinkAsync(tracked, []);
        await repo.AddLinkAsync(existing, []);

        var preview = await repo.PreviewLinkCleanupForLinkAsync(tracked.Id, LinkCleanupPresets.Quick);
        var change = Assert.Single(preview.Changes);
        Assert.True(change.Conflict);
        Assert.Equal(1, preview.ConflictCount);

        var result = await repo.ApplyLinkCleanupForLinkAsync(tracked.Id, LinkCleanupPresets.Quick);
        Assert.Equal(0, result.Updated);
        Assert.Equal(1, result.SkippedConflicts);
        Assert.Equal("https://example.com/page?utm_source=x", (await repo.GetLinkAsync(tracked.Id))!.Url);
    }

    [Fact]
    public async Task GitHubTitles_AreUnifiedUnlessUserCustomized()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var prefixed = LinkFactory.CreateManual(
            "https://github.com/wtdcode/CelesteExtractor/tree/master/CelesteExtractor",
            "GitHub – wtdcode/CelesteExtractor: A decompiled Celeste project", "", "", []);
        var bare = LinkFactory.CreateManual(
            "https://github.com/OpenStarbound/OpenStarbound",
            "Starbound 游戏源码的 C++ 分支项目", "", "", []);
        var custom = LinkFactory.CreateManual(
            "https://github.com/octo/custom", "octo/custom", "", "", []);
        await repo.AddLinkAsync(prefixed, []);
        await repo.AddLinkAsync(bare, []);
        await repo.AddLinkAsync(custom, []);

        // A user-edited title marks the link as customized.
        await repo.UpdateDetailsAsync(custom.Id, "我的自定义标题", custom.Url, "", "", "", "", []);
        var savedCustom = await repo.GetLinkAsync(custom.Id);
        Assert.NotNull(savedCustom);
        Assert.True(savedCustom!.TitleCustomized);

        var preview = await repo.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick);
        Assert.Equal(2, preview.TotalCount);
        Assert.Contains(preview.Changes, c => c.LinkId == prefixed.Id &&
                                              c.NewTitle == "wtdcode/CelesteExtractor" &&
                                              c.HasTitleChange);
        Assert.Contains(preview.Changes, c => c.LinkId == bare.Id &&
                                              c.NewTitle == "OpenStarbound/OpenStarbound");
        Assert.DoesNotContain(preview.Changes, c => c.LinkId == custom.Id);

        var result = await repo.ApplyLinkCleanupAsync(LinkCleanupPresets.Quick);
        Assert.Equal(2, result.Updated);

        var links = await repo.GetLinksAsync();
        Assert.Equal("wtdcode/CelesteExtractor", Assert.Single(links, l => l.Id == prefixed.Id).Title);
        Assert.Equal("OpenStarbound/OpenStarbound", Assert.Single(links, l => l.Id == bare.Id).Title);
        Assert.Equal("我的自定义标题", Assert.Single(links, l => l.Id == custom.Id).Title);

        // Applying the cleanup again does not touch the customized title or canonical titles.
        Assert.False((await repo.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick)).HasChanges);
    }

    [Fact]
    public async Task GitHubTitleRule_IsOptionalInDeepCleanup_AndUndoRestoresTitle()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var link = LinkFactory.CreateManual(
            "https://github.com/octo/hello", "GitHub – octo/hello: greeting library", "", "", []);
        await repo.AddLinkAsync(link, []);

        // Without the title rule, only the URL rules run and the title is untouched.
        var withoutTitle = await repo.PreviewLinkCleanupAsync(LinkCleanupRules.RemoveTrackingParameters);
        Assert.False(withoutTitle.HasChanges);

        var preview = await repo.PreviewLinkCleanupForLinkAsync(link.Id, LinkCleanupPresets.Quick);
        var change = Assert.Single(preview.Changes);
        Assert.False(change.Conflict);
        Assert.True(change.HasTitleChange);
        Assert.Equal("GitHub – octo/hello: greeting library", change.Title);
        Assert.Equal("octo/hello", change.NewTitle);

        var result = await repo.ApplyLinkCleanupForLinkAsync(link.Id, LinkCleanupPresets.Quick);
        Assert.Equal(1, result.Updated);
        Assert.Equal("octo/hello", (await repo.GetLinkAsync(link.Id))!.Title);

        // Undo restores both URL and the previous title.
        Assert.True(await repo.SetLinkUrlAsync(link.Id, change.OldUrl, change.Title));
        var restored = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(restored);
        Assert.Equal("https://github.com/octo/hello", restored!.Url);
        Assert.Equal("GitHub – octo/hello: greeting library", restored.Title);
        Assert.False(restored.TitleCustomized);
    }

    [Fact]
    public async Task CleanupScopes_LimitPreviewAndApplyToCategoryOrFolderSubtree()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var parentFolder = await repo.AddFolderAsync(null, "Parent");
        var childFolder = await repo.AddFolderAsync(parentFolder.Id, "Child");
        var otherFolder = await repo.AddFolderAsync(null, "Other");

        var parentLink = LinkFactory.CreateManual("https://example.com/a?utm_source=x", "A", "", "", []);
        var childLink = LinkFactory.CreateManual("https://example.com/b?utm_source=x", "B", "", "", []);
        var otherLink = LinkFactory.CreateManual("https://example.com/c?utm_source=x", "C", "", "", []);
        var unfiledDoneLink = LinkFactory.CreateManual("https://example.com/d?utm_source=x", "D", "", "", []);
        var archivedLink = LinkFactory.CreateManual("https://example.com/e?utm_source=x", "E", "", "", []);
        var githubLink = LinkFactory.CreateManual(
            "https://github.com/octo/repo/tree/main/x?utm_source=x", "GH", "", "", []);

        foreach (var link in new[] { parentLink, childLink, otherLink, unfiledDoneLink, archivedLink, githubLink })
            await repo.AddLinkAsync(link, []);

        await repo.MoveLinksAsync([parentLink.Id], parentFolder.Id);
        await repo.MoveLinksAsync([childLink.Id], childFolder.Id);
        await repo.MoveLinksAsync([otherLink.Id, githubLink.Id], otherFolder.Id);
        await repo.SetFavoriteAsync(childLink.Id, true);
        await repo.UpdateLinkCheckAsync(parentLink.Id, LinkHealthStatus.Broken, 404, "not found", DateTimeOffset.UtcNow);
        await repo.SetAnalysisStateAsync(unfiledDoneLink.Id, AnalysisStatus.Done);
        await repo.SetArchivedAsync(archivedLink.Id, true);

        static HashSet<string> Ids(LinkCleanupPreview preview) => preview.Changes.Select(c => c.LinkId).ToHashSet(StringComparer.Ordinal);
        var rules = LinkCleanupPresets.Quick;

        Assert.Equal(
            new HashSet<string>([parentLink.Id, childLink.Id], StringComparer.Ordinal),
            Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.Folder(parentFolder.Id))));
        Assert.Equal(
            new HashSet<string>([childLink.Id], StringComparer.Ordinal),
            Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.Favorites)));
        Assert.Equal(
            new HashSet<string>([parentLink.Id], StringComparer.Ordinal),
            Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.Broken)));
        Assert.Equal(
            new HashSet<string>([archivedLink.Id], StringComparer.Ordinal),
            Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.Archived)));
        Assert.Equal(
            new HashSet<string>([githubLink.Id], StringComparer.Ordinal),
            Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.GitHub)));
        Assert.Equal(
            new HashSet<string>([unfiledDoneLink.Id], StringComparer.Ordinal),
            Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.Unfiled)));
        Assert.Equal(
            new HashSet<string>([parentLink.Id, childLink.Id, otherLink.Id, githubLink.Id], StringComparer.Ordinal),
            Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.Pending)));
        var allIds = Ids(await repo.PreviewLinkCleanupAsync(rules, LinkCleanupScopes.All));
        Assert.Contains(parentLink.Id, allIds);
        Assert.DoesNotContain(archivedLink.Id, allIds);

        var result = await repo.ApplyLinkCleanupAsync(rules, LinkCleanupScopes.Folder(parentFolder.Id));
        Assert.Equal(2, result.Updated);
        Assert.Equal(0, result.SkippedConflicts);

        var links = await repo.GetLinksAsync();
        Assert.Equal("https://example.com/a", Assert.Single(links, l => l.Id == parentLink.Id).Url);
        Assert.Equal("https://example.com/b", Assert.Single(links, l => l.Id == childLink.Id).Url);
        Assert.Contains("utm_source", Assert.Single(links, l => l.Id == otherLink.Id).Url);
        Assert.Contains("utm_source", Assert.Single(links, l => l.Id == unfiledDoneLink.Id).Url);
        Assert.Contains("utm_source", Assert.Single(links, l => l.Id == archivedLink.Id).Url);
        Assert.Contains("utm_source", Assert.Single(links, l => l.Id == githubLink.Id).Url);
    }

    [Fact]
    public async Task ConflictCleanup_CanBeResolvedIndividuallyByMergingIntoTarget()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var source = LinkFactory.CreateManual(
            "https://github.com/octo/repo/tree/main/src?utm_source=x", "Source subpage", "", "", []);
        var target = LinkFactory.CreateManual("https://github.com/octo/repo", "Target", "", "", []);
        await repo.AddLinkAsync(source, ["shared", "source-only"]);
        await repo.AddLinkAsync(target, ["shared", "target-only"]);

        var preview = await repo.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick);
        var anomaly = Assert.Single(preview.Anomalies);
        Assert.Equal(LinkCleanupIssueKind.Conflict, anomaly.Kind);
        Assert.Equal(source.Id, anomaly.LinkId);
        Assert.Equal("https://github.com/octo/repo", anomaly.NewUrl);

        var result = await repo.ResolveLinkCleanupConflictAsync(anomaly.LinkId, anomaly.NewUrl, anomaly.NewTitle);

        Assert.Equal(LinkCleanupConflictResolutionKind.MergedIntoExisting, result.Kind);
        Assert.Equal(target.Id, result.TargetLinkId);
        var links = await repo.GetLinksAsync();
        Assert.DoesNotContain(links, l => l.Id == source.Id);
        var savedTarget = Assert.Single(links, l => l.Id == target.Id);
        Assert.Contains("source-only", savedTarget.Tags);
        Assert.Contains("shared", savedTarget.Tags);
        Assert.Contains("target-only", savedTarget.Tags);
        Assert.Contains(await repo.GetDeletedLinksAsync(), l => l.Id == source.Id);
        Assert.Empty((await repo.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick)).Anomalies);
    }

    [Fact]
    public async Task ConflictCleanup_UpdatesInPlaceWhenTargetNoLongerExists()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var source = LinkFactory.CreateManual(
            "https://github.com/octo/lone/tree/main/src", "Subpage", "", "", []);
        await repo.AddLinkAsync(source, []);

        var result = await repo.ResolveLinkCleanupConflictAsync(
            source.Id, "https://github.com/octo/lone", "octo/lone");

        Assert.Equal(LinkCleanupConflictResolutionKind.UpdatedInPlace, result.Kind);
        var saved = await repo.GetLinkAsync(source.Id);
        Assert.NotNull(saved);
        Assert.Equal("https://github.com/octo/lone", saved!.Url);
        Assert.Equal("octo/lone", saved.Title);
    }

    [Fact]
    public async Task RepositoryCleanup_ReportsLegacyInvalidUrlsAsAnomalies()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var valid = LinkFactory.CreateManual("https://example.com/page?utm_source=x", "Valid", "", "", []);
        await repo.AddLinkAsync(valid, []);
        repo.Orm.Insert(new Kumoa.Core.Storage.LinkEntity
        {
            Id = "legacy-invalid",
            Url = "mailto:someone@example.com",
            NormalizedUrl = "mailto:someone@example.com",
            ActiveUrlKey = "mailto:someone@example.com",
            Title = "Legacy mail link",
            CreatedAtUtc = DateTime.UtcNow,
            ImportedAtUtc = DateTime.UtcNow,
        }).ExecuteAffrows();

        var preview = await repo.PreviewLinkCleanupAsync(LinkCleanupPresets.Quick);

        Assert.Equal(1, preview.UpdateCount);
        var anomaly = Assert.Single(preview.Anomalies);
        Assert.Equal("legacy-invalid", anomaly.LinkId);
        Assert.Equal(LinkCleanupIssueKind.InvalidUrl, anomaly.Kind);
        Assert.Equal(string.Empty, anomaly.NewUrl);
    }

    [Fact]
    public async Task NonHttpUrls_AreRejectedByCleaner()
    {
        Assert.False(LinkCleaner.TryCleanUrl("ftp://example.com/file", LinkCleanupPresets.Quick, out _));
        Assert.False(LinkCleaner.TryCleanUrl("not a url", LinkCleanupPresets.Quick, out _));
    }
}
