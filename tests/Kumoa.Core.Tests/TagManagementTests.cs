using Kumoa.Core.Models;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class TagManagementTests
{
    [Fact]
    public async Task TagSummaries_CountActiveLinksAndSources()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var a = LinkFactory.CreateManual("https://example.com/a", "A", "", "", ["dotnet", "tools"]);
        var b = LinkFactory.CreateManual("https://example.com/b", "B", "", "", ["dotnet"]);
        await repo.AddLinkAsync(a, a.Tags);
        await repo.AddLinkAsync(b, b.Tags);
        await repo.UpdateAnalysisSuccessAsync(a.Id, "s", "c", ["tools", "llm-only"], "P", "M");

        var summaries = await repo.GetTagSummariesAsync();
        var dotnet = summaries.Single(t => t.Name == "dotnet");
        Assert.Equal(2, dotnet.LinkCount);
        Assert.Equal([TagSources.Manual], dotnet.Sources);
        var tools = summaries.Single(t => t.Name == "tools");
        Assert.Equal(1, tools.LinkCount);
        Assert.Equal([TagSources.Llm, TagSources.Manual], tools.Sources);

        // Deleting a link (soft delete) removes it from active counts but keeps the tag assigned in trash.
        await repo.DeleteLinksAsync([b.Id]);
        var afterDelete = await repo.GetTagSummariesAsync();
        Assert.Equal(1, afterDelete.Single(t => t.Name == "dotnet").LinkCount);
    }

    [Fact]
    public async Task RenameTag_ChangesNameAndKeepsSourcesAndLinks()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var a = LinkFactory.CreateManual("https://example.com/a", "A", "", "", ["dotnet"]);
        await repo.AddLinkAsync(a, a.Tags);
        await repo.UpdateAnalysisSuccessAsync(a.Id, "s", "c", ["dotnet"], "P", "M");

        var result = await repo.RenameTagAsync("dotnet", ".NET");
        Assert.False(result.Merged);
        Assert.Equal(".NET", result.TargetName);
        Assert.Equal(1, result.LinksAffected);

        var link = (await repo.GetLinksAsync()).Single();
        Assert.Contains(".NET", link.Tags);
        Assert.DoesNotContain("dotnet", link.Tags);
        var sources = repo.Orm.Select<LinkTagEntity>().ToList()
            .Where(lt => lt.LinkId == a.Id)
            .Select(lt => lt.Source)
            .OrderBy(s => s)
            .ToList();
        Assert.Equal([TagSources.Llm, TagSources.Manual], sources);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RenameTagAsync("missing", "x"));
    }

    [Fact]
    public async Task RenameTag_ExistingTarget_MergesAssociationsAndDropsDuplicates()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var a = LinkFactory.CreateManual("https://example.com/a", "A", "", "", ["dotnet", ".NET"]);
        var b = LinkFactory.CreateManual("https://example.com/b", "B", "", "", ["dotnet"]);
        await repo.AddLinkAsync(a, a.Tags);
        await repo.AddLinkAsync(b, b.Tags);
        // a has both manual "dotnet" and manual ".net"; add an LLM "dotnet" on a too.
        await repo.UpdateAnalysisSuccessAsync(a.Id, "s", "c", ["dotnet"], "P", "M");

        var result = await repo.RenameTagAsync("dotnet", ".NET");
        Assert.True(result.Merged);
        Assert.Equal(".NET", result.TargetName);
        Assert.Equal(2, result.LinksAffected);

        var links = await repo.GetLinksAsync();
        var linkA = links.Single(l => l.Id == a.Id);
        var linkB = links.Single(l => l.Id == b.Id);
        Assert.Equal([".NET"], linkA.Tags);
        Assert.Equal([".NET"], linkB.Tags);
        Assert.DoesNotContain(repo.Orm.Select<TagEntity>().ToList(), t => t.Name == "dotnet");

        // a keeps manual + llm sources for the merged tag, without duplicates.
        var aSources = repo.Orm.Select<LinkTagEntity>().ToList().Where(lt => lt.LinkId == a.Id).Select(lt => lt.Source).OrderBy(s => s).ToList();
        Assert.Equal([TagSources.Llm, TagSources.Manual], aSources);
    }

    [Fact]
    public async Task DeleteTagAndDeleteOrphans_Work()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var a = LinkFactory.CreateManual("https://example.com/a", "A", "", "", ["keep", "drop"]);
        await repo.AddLinkAsync(a, a.Tags);
        var orphans = await repo.DeleteOrphanTagsAsync();
        Assert.Equal(0, orphans);

        Assert.True(await repo.DeleteTagAsync("drop"));
        var link = (await repo.GetLinksAsync()).Single();
        Assert.Equal(["keep"], link.Tags);
        Assert.DoesNotContain(repo.Orm.Select<TagEntity>().ToList(), t => t.Name == "drop");

        // Deleting the last user of a tag leaves the tag row as an orphan until cleanup.
        Assert.True(await repo.DeleteTagAsync("keep"));
        var compact = await repo.DeleteOrphanTagsAsync();
        Assert.Equal(0, compact);
        Assert.False(await repo.DeleteTagAsync("keep"));
    }
}
