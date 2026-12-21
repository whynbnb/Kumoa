using Kumoa.Core.Models;
using Kumoa.Core.Storage;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Tests;

public class VirtualFolderTests
{
    private static string Normalize(string url)
    {
        UrlNormalizer.TryNormalize(url, out var normalized, out _);
        return normalized;
    }

    private static SyncItemRecord SyncItem(string url, string title) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Url = url,
        NormalizedUrl = Normalize(url),
        Title = title,
        FullName = title,
        IsInSource = true,
        FirstSeenAtUtc = DateTimeOffset.UtcNow,
        LastSeenAtUtc = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task VirtualFolder_ReferenceCounting_SharedWithNormalFolder_SurvivesFolderDeletion()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var folder = await repo.AddFolderAsync(null, "Bookmarks");
        var link = LinkFactory.CreateManual("https://example.com/shared", "Shared", "Bookmarks", "", []);
        Assert.True(await repo.AddLinkAsync(link, []));

        var root = await repo.AddVirtualFolderAsync(null, "Shared");
        var child = await repo.AddVirtualFolderAsync(root.Id, "Child");
        Assert.Equal(1, await repo.AddLinksToVirtualFolderAsync(child.Id, [link.Id]));
        // Adding the same link again is idempotent.
        Assert.Equal(0, await repo.AddLinksToVirtualFolderAsync(child.Id, [link.Id]));

        var reloaded = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(reloaded);
        Assert.True(reloaded!.IsVirtual);
        Assert.False(reloaded.IsVirtualOnly);
        Assert.Equal(2, reloaded.ReferenceCount);
        Assert.True(reloaded.HasBaseReference);
        Assert.Equal("Bookmarks", reloaded.FolderPath);
        Assert.Equal([child.Id], reloaded.VirtualFolderIds);
        Assert.Equal(["Shared / Child"], reloaded.VirtualFolderPaths);
        var membership = Assert.Single(repo.Orm.Select<VirtualFolderLinkEntity>().ToList());
        Assert.Equal(child.Id, membership.VirtualFolderId);
        Assert.Equal(link.Id, membership.LinkId);
        Assert.Equal(1, membership.RefCount);

        // Deleting the external normal folder releases only its reference. The link stays active in
        // the virtual folder because its own reference count is still 1.
        var deleted = await repo.DeleteFolderAsync(folder.Id);
        Assert.Equal(1, deleted.FoldersDeleted);
        Assert.Equal(0, deleted.LinksDeleted);
        var surviving = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(surviving);
        Assert.Equal(string.Empty, surviving!.FolderId);
        Assert.Equal(string.Empty, surviving.FolderPath);
        Assert.False(surviving.HasBaseReference);
        Assert.True(surviving.IsVirtualOnly);
        Assert.Equal(1, surviving.ReferenceCount);
        Assert.Equal(["Shared / Child"], surviving.VirtualFolderPaths);
        Assert.DoesNotContain(await repo.GetLinksAsync(), l => l.Id == link.Id && l.IsDeleted);

        // Removing the link from the virtual folder tree releases the last reference -> trash.
        var removed = await repo.RemoveLinksFromVirtualFolderAsync(root.Id, [link.Id]);
        Assert.Equal(1, removed.MembershipsRemoved);
        Assert.Equal(1, removed.LinksDeleted);
        Assert.Empty(await repo.GetLinksAsync());
        var trashed = await repo.GetDeletedLinksAsync();
        Assert.Contains(trashed, l => l.Id == link.Id);
        Assert.Empty(repo.Orm.Select<VirtualFolderLinkEntity>().ToList());

        // Restoring from the trash gives the link a normal library reference again.
        var restored = await repo.RestoreLinksAsync([link.Id]);
        Assert.Equal(1, restored.Restored);
        var active = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(active);
        Assert.Equal(1, active!.ReferenceCount);
        Assert.True(active.HasBaseReference);
        Assert.False(active.IsVirtual);
    }

    [Fact]
    public async Task SyncMerge_CollisionWithBookmarkedLink_SharesItThroughVirtualFolder()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var folder = await repo.AddFolderAsync(null, "Dev");
        var existing = LinkFactory.CreateManual("https://github.com/octo/alpha", "Custom title", "Dev", "notes", []);
        Assert.True(await repo.AddLinkAsync(existing, []));

        var source = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Stars",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "octo",
            TargetFolder = "Stars / octo",
        });
        await repo.ApplySyncSnapshotAsync(source.Id, [SyncItem("https://github.com/octo/alpha", "octo/alpha")]);
        var item = Assert.Single(await repo.GetSyncItemsAsync(source.Id));
        Assert.True(item.IsInLibrary);
        Assert.Equal(existing.Id, item.ExistingLinkId);

        var merge = await repo.MergeSyncItemsAsync(source.Id, [item.Id]);
        Assert.Equal(0, merge.Added);
        Assert.Equal(1, merge.Existing);
        Assert.Equal(1, merge.Shared);

        // No duplicate link and the original bookmark folder is untouched.
        var only = Assert.Single(await repo.GetLinksAsync());
        Assert.Equal(existing.Id, only.Id);
        Assert.Equal("Custom title", only.Title);
        Assert.Equal("Dev", only.FolderPath);
        Assert.Equal(2, only.ReferenceCount);
        Assert.Equal(["Stars / octo"], only.VirtualFolderPaths);
        Assert.True(only.IsVirtual);

        var itemAfter = Assert.Single(await repo.GetSyncItemsAsync(source.Id));
        Assert.True(itemAfter.IsMerged);
        Assert.Equal(existing.Id, itemAfter.MergedLinkId);

        // Deleting the external bookmark folder keeps the shared link alive in the sync virtual folder.
        var folderDelete = await repo.DeleteFolderAsync(folder.Id);
        Assert.Equal(0, folderDelete.LinksDeleted);
        var alive = await repo.GetLinkAsync(existing.Id);
        Assert.NotNull(alive);
        Assert.Equal(1, alive!.ReferenceCount);
        Assert.False(alive.HasBaseReference);
        Assert.Equal(["Stars / octo"], alive.VirtualFolderPaths);

        // Deleting the virtual folder releases the final reference -> trash.
        var virtualFolder = (await repo.GetVirtualFoldersAsync()).Single(f => f.Path == "Stars / octo");
        var virtualDelete = await repo.DeleteVirtualFolderAsync(virtualFolder.Id);
        Assert.Equal(1, virtualDelete.LinksDeleted);
        Assert.Empty(await repo.GetLinksAsync());
        Assert.Contains(await repo.GetDeletedLinksAsync(), l => l.Id == existing.Id);
    }

    [Fact]
    public async Task ConvertFolderAndTag_CreateVirtualFoldersAndPreserveLinks()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        await repo.ImportAsync(
        [
            new BookmarkEntry { Url = "https://example.com/a", Title = "A", FolderPath = "Dev", FolderSegments = ["Dev"] },
            new BookmarkEntry { Url = "https://example.com/b", Title = "B", FolderPath = "Dev / Sub", FolderSegments = ["Dev", "Sub"] },
            new BookmarkEntry { Url = "https://example.com/c", Title = "C", FolderPath = "Reading", FolderSegments = ["Reading"], Tags = ["reading-list"] },
        ],
        [
            new BookmarkFolder { Name = "Dev", SortOrder = 0, Children = [new BookmarkFolder { Name = "Sub", SortOrder = 0 }] },
            new BookmarkFolder { Name = "Reading", SortOrder = 1 },
        ]);

        var links = await repo.GetLinksAsync();
        var a = links.Single(l => l.Url == "https://example.com/a");
        var b = links.Single(l => l.Url == "https://example.com/b");
        var c = links.Single(l => l.Url == "https://example.com/c");
        var dev = (await repo.GetFoldersAsync()).Single(f => f.Path == "Dev");

        var converted = await repo.ConvertFolderToVirtualFolderAsync(dev.Id);
        Assert.Equal(2, converted.FoldersConverted);
        Assert.Equal(2, converted.LinksLinked);

        var virtualFolders = await repo.GetVirtualFoldersAsync();
        Assert.Contains(virtualFolders, f => f.Path == "Dev" && f.IncludeInTotalsAndAnalysis);
        Assert.Contains(virtualFolders, f => f.Path == "Dev / Sub" && f.IncludeInTotalsAndAnalysis);
        var normalFolders = await repo.GetFoldersAsync();
        Assert.DoesNotContain(normalFolders, f => f.Path == "Dev" || f.Path == "Dev / Sub");
        Assert.Contains(normalFolders, f => f.Path == "Reading");
        // Converted folder shells are hidden from the trash.
        Assert.DoesNotContain(await repo.GetDeletedFoldersAsync(), f => f.Path == "Dev" || f.Path == "Dev / Sub");

        links = await repo.GetLinksAsync();
        var convertedA = links.Single(l => l.Id == a.Id);
        var convertedB = links.Single(l => l.Id == b.Id);
        Assert.Equal(string.Empty, convertedA.FolderPath);
        Assert.Equal(["Dev"], convertedA.VirtualFolderPaths);
        Assert.False(convertedA.HasBaseReference);
        Assert.Equal(1, convertedA.ReferenceCount);
        Assert.Equal(["Dev / Sub"], convertedB.VirtualFolderPaths);
        Assert.False(convertedB.HasBaseReference);
        Assert.Equal(1, convertedB.ReferenceCount);
        Assert.All(repo.Orm.Select<VirtualFolderLinkEntity>().ToList(), m => Assert.Equal(1, m.RefCount));

        // Convert a tag into a root virtual folder. The tag disappears, links stay alive and gain
        // one shared reference on top of their normal library reference.
        var tagConverted = await repo.ConvertTagToVirtualFolderAsync("reading-list");
        Assert.Equal(1, tagConverted.LinksLinked);
        virtualFolders = await repo.GetVirtualFoldersAsync();
        Assert.Contains(virtualFolders, f => f.Path == "reading-list");
        var afterTag = await repo.GetLinkAsync(c.Id);
        Assert.NotNull(afterTag);
        Assert.Contains("reading-list", afterTag!.VirtualFolderPaths);
        Assert.Equal("Reading", afterTag.FolderPath);
        Assert.Equal(2, afterTag.ReferenceCount);
        Assert.True(afterTag.HasBaseReference);
        Assert.DoesNotContain("reading-list", afterTag.Tags);
        Assert.DoesNotContain(repo.Orm.Select<TagEntity>().ToList(), t => t.Name == "reading-list");
        Assert.DoesNotContain(repo.Orm.Select<LinkTagEntity>().ToList(), lt => lt.LinkId == c.Id);

        var tagVirtual = virtualFolders.Single(f => f.Path == "reading-list");
        Assert.False(tagVirtual.IncludeInTotalsAndAnalysis);
        var deleteVirtual = await repo.DeleteVirtualFolderAsync(tagVirtual.Id);
        Assert.Equal(0, deleteVirtual.LinksDeleted);
        var stillThere = await repo.GetLinkAsync(c.Id);
        Assert.NotNull(stillThere);
        Assert.Equal(1, stillThere!.ReferenceCount);
        Assert.Equal("Reading", stillThere.FolderPath);
        Assert.Empty(stillThere.VirtualFolderPaths);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.ConvertTagToVirtualFolderAsync("reading-list"));
    }

    [Fact]
    public async Task VirtualFolder_Delete_ReleasesSharedReferences_AndTrashesVirtualOnlyLinks()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var folder = await repo.AddFolderAsync(null, "Dev");
        var shared = LinkFactory.CreateManual("https://example.com/shared", "Shared", "Dev", "", []);
        Assert.True(await repo.AddLinkAsync(shared, []));

        var vf = await repo.AddVirtualFolderAsync(null, "Feed");
        var source = await repo.CreateSyncSourceAsync(new SyncSourceRecord
        {
            Name = "Feed sync",
            Kind = LinkSyncKinds.GitHubStars,
            Owner = "octo",
            TargetFolder = "Feed",
            FolderLayout = WeeklyFolderLayouts.Flat,
        });
        await repo.ApplySyncSnapshotAsync(source.Id, [SyncItem("https://example.com/only", "Only")]);
        var item = Assert.Single(await repo.GetSyncItemsAsync(source.Id));
        var virtualMerge = await repo.MergeSyncItemsAsync(source.Id, [item.Id]);
        Assert.Equal(1, virtualMerge.Added);
        var virtualOnly = (await repo.GetLinksAsync()).Single(l => l.Url == "https://example.com/only");
        Assert.False(virtualOnly.HasBaseReference);
        Assert.Equal(1, virtualOnly.ReferenceCount);

        Assert.Equal(1, await repo.AddLinksToVirtualFolderAsync(vf.Id, [shared.Id]));
        Assert.Equal(2, (await repo.GetLinkAsync(shared.Id))!.ReferenceCount);

        var deleted = await repo.DeleteVirtualFolderAsync(vf.Id);
        Assert.Equal(1, deleted.FoldersDeleted);
        Assert.Equal(2, deleted.MembershipsRemoved);
        Assert.Equal(1, deleted.LinksDeleted);

        var remaining = await repo.GetLinksAsync();
        var sharedAfter = Assert.Single(remaining);
        Assert.Equal(shared.Id, sharedAfter.Id);
        Assert.Equal(folder.Id, sharedAfter.FolderId);
        Assert.Equal("Dev", sharedAfter.FolderPath);
        Assert.Equal(1, sharedAfter.ReferenceCount);
        Assert.Empty(sharedAfter.VirtualFolderIds);
        Assert.DoesNotContain(remaining, l => l.Id == virtualOnly.Id);
        Assert.Contains(await repo.GetDeletedLinksAsync(), l => l.Id == virtualOnly.Id);
        Assert.Empty(await repo.GetVirtualFoldersAsync());
        Assert.NotEmpty(await repo.GetDeletedVirtualFoldersAsync());

        await repo.CompactAsync();
        Assert.Empty(await repo.GetDeletedVirtualFoldersAsync());
        Assert.Empty(repo.Orm.Select<VirtualFolderLinkEntity>().ToList());
    }

    [Fact]
    public async Task VirtualFolder_RenameMove_UpdatesDisplayPaths_AndBackupRoundTripsReferences()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var folder = await repo.AddFolderAsync(null, "Dev");
        var link = LinkFactory.CreateManual("https://example.com/a", "A", "Dev", "", []);
        Assert.True(await repo.AddLinkAsync(link, []));
        var root = await repo.AddVirtualFolderAsync(null, "Collections");
        var child = await repo.AddVirtualFolderAsync(root.Id, "Reading");
        Assert.Equal(1, await repo.AddLinksToVirtualFolderAsync(child.Id, [link.Id]));

        await repo.RenameVirtualFolderAsync(child.Id, "Articles");
        var renamed = await repo.GetLinkAsync(link.Id);
        Assert.Equal(["Collections / Articles"], renamed!.VirtualFolderPaths);

        var moved = await repo.AddVirtualFolderAsync(null, "Other");
        await repo.MoveVirtualFolderAsync(child.Id, moved.Id);
        var movedLink = await repo.GetLinkAsync(link.Id);
        Assert.Equal(["Other / Articles"], movedLink!.VirtualFolderPaths);

        var backup = await repo.ExportLibraryAsync();
        Assert.Equal(3, backup.VirtualFolders.Count);
        var membership = Assert.Single(backup.VirtualFolderLinks);
        Assert.Equal(child.Id, membership.VirtualFolderId);
        Assert.Equal(link.Id, membership.LinkId);
        Assert.Equal(1, membership.RefCount);

        // Mutate, then restore and verify virtual memberships and reference counts survive.
        await repo.DeleteVirtualFolderAsync(moved.Id);
        Assert.DoesNotContain(await repo.GetVirtualFoldersAsync(), f => f.Path == "Other / Articles");
        var afterDelete = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(afterDelete);
        Assert.Equal("Dev", afterDelete!.FolderPath);
        Assert.Empty(afterDelete.VirtualFolderPaths);
        Assert.Equal(1, afterDelete.ReferenceCount);
        await repo.RestoreLibraryAsync(backup);

        var restored = await repo.GetLinkAsync(link.Id);
        Assert.NotNull(restored);
        Assert.Equal("Dev", restored!.FolderPath);
        Assert.Equal(["Other / Articles"], restored.VirtualFolderPaths);
        Assert.Equal(2, restored.ReferenceCount);
        Assert.True(restored.HasBaseReference);
        Assert.Equal(3, (await repo.GetVirtualFoldersAsync()).Count);
        Assert.Equal(1, Assert.Single(repo.Orm.Select<VirtualFolderLinkEntity>().ToList()).RefCount);
    }

    [Fact]
    public async Task VirtualFolder_IncludeInTotals_TogglesSubtreeAndRoundTripsBackup()
    {
        using var temp = new TempDirectory();
        var repo = new LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();

        var root = await repo.AddVirtualFolderAsync(null, "Weekly");
        var child = await repo.AddVirtualFolderAsync(root.Id, "Issue 1");
        var other = await repo.AddVirtualFolderAsync(null, "Other");
        Assert.All(await repo.GetVirtualFoldersAsync(), f => Assert.False(f.IncludeInTotalsAndAnalysis));

        Assert.Equal(2, await repo.SetVirtualFolderIncludeInTotalsAsync(root.Id, true));
        var folders = await repo.GetVirtualFoldersAsync();
        Assert.True(folders.Single(f => f.Id == root.Id).IncludeInTotalsAndAnalysis);
        Assert.True(folders.Single(f => f.Id == child.Id).IncludeInTotalsAndAnalysis);
        Assert.False(folders.Single(f => f.Id == other.Id).IncludeInTotalsAndAnalysis);

        // New children inherit the parent's inclusion flag.
        var grandchild = await repo.AddVirtualFolderAsync(child.Id, "Sub");
        Assert.True(grandchild.IncludeInTotalsAndAnalysis);

        // Disabling a child overrides the parent only for that subtree.
        Assert.Equal(2, await repo.SetVirtualFolderIncludeInTotalsAsync(child.Id, false));
        folders = await repo.GetVirtualFoldersAsync();
        Assert.True(folders.Single(f => f.Id == root.Id).IncludeInTotalsAndAnalysis);
        Assert.False(folders.Single(f => f.Id == child.Id).IncludeInTotalsAndAnalysis);
        Assert.False(folders.Single(f => f.Id == grandchild.Id).IncludeInTotalsAndAnalysis);

        var backup = await repo.ExportLibraryAsync();
        Assert.True(backup.VirtualFolders.Single(f => f.Id == root.Id).IncludeInTotalsAndAnalysis);
        Assert.False(backup.VirtualFolders.Single(f => f.Id == child.Id).IncludeInTotalsAndAnalysis);
        Assert.False(backup.VirtualFolders.Single(f => f.Id == grandchild.Id).IncludeInTotalsAndAnalysis);

        await repo.SetVirtualFolderIncludeInTotalsAsync(root.Id, false);
        Assert.All(await repo.GetVirtualFoldersAsync(), f => Assert.False(f.IncludeInTotalsAndAnalysis));
        await repo.RestoreLibraryAsync(backup);
        folders = await repo.GetVirtualFoldersAsync();
        Assert.True(folders.Single(f => f.Id == root.Id).IncludeInTotalsAndAnalysis);
        Assert.False(folders.Single(f => f.Id == child.Id).IncludeInTotalsAndAnalysis);
    }
}
