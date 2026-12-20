using Kumoa.Core.Models;
using Kumoa.Core.Parsing;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class BackupTests
{
    private static BookmarkFolder Folder(string name, int order, params BookmarkFolder[] children)
        => new() { Name = name, SortOrder = order, Children = [.. children] };

    private static async Task<(LinkRepository Repo, string DbPath)> CreateSeededAsync(TempDirectory temp)
    {
        var dbPath = Path.Combine(temp.Path, "kumoa.db");
        var repo = new LinkRepository(dbPath);
        await repo.InitializeAsync();
        BookmarkFolder[] tree =
        [
            Folder("Work", 0,
                Folder("Empty sub", 0),
                Folder("Projects", 1, Folder("Deep", 0))),
            Folder("Reading", 1),
        ];
        BookmarkEntry[] entries =
        [
            new()
            {
                Url = "https://github.com/octo/hello",
                Title = "Hello repo",
                FolderPath = "Work / Projects / Deep",
                FolderSegments = ["Work", "Projects", "Deep"],
                SourceBrowser = "Chromium",
                Tags = ["manual-tag"],
            },
            new()
            {
                Url = "https://example.com/article",
                Title = "Article",
                FolderPath = "Work",
                FolderSegments = ["Work"],
                SourceBrowser = "Firefox",
                Tags = ["imported-tag"],
            },
        ];
        await repo.ImportAsync(entries, tree);

        var links = await repo.GetLinksAsync();
        var repoLink = links.First(l => l.Url.Contains("octo/hello", StringComparison.Ordinal));
        await repo.UpdateGitHubAsync(repoLink.Id, new GitHubRepoInfo(
            "octo", "hello", "octo/hello", "Say hello", 1234, 56, "C#", ["cli", "demo"],
            "MIT", "https://example.com", "main", "https://github.com/octo/hello", false));
        await repo.UpdateAnalysisSuccessAsync(repoLink.Id, "A friendly greeting tool.", "工具", ["greeting", "CLI"], "Test", "model");
        await repo.SetFavoriteAsync(repoLink.Id, true);
        var article = links.First(l => l.Url.Contains("example.com/article", StringComparison.Ordinal));
        await repo.UpdateAnalysisSuccessAsync(article.Id, "An article summary.", "阅读", ["reading"], "Test", "model");
        return (repo, dbPath);
    }

    [Fact]
    public async Task ExportAndRestore_RoundTripsFoldersOrderLinksMetadataAndTagSources()
    {
        using var temp = new TempDirectory();
        var (repo, _) = await CreateSeededAsync(temp);
        var backup = await repo.ExportLibraryAsync();

        Assert.Equal(1, backup.FormatVersion);
        Assert.Equal(5, backup.Folders.Count);
        Assert.Equal(2, backup.Links.Count);
        Assert.Contains(backup.Folders, f => f.Name == "Empty sub");
        Assert.Equal(["Work", "Reading"], backup.Folders.Where(f => f.ParentId == string.Empty).OrderBy(f => f.SortOrder).Select(f => f.Name));

        // Mutate the library heavily before restoring.
        await repo.DeleteLinksAsync((await repo.GetLinksAsync()).Select(l => l.Id).ToList());
        await repo.AddLinkAsync(LinkFactory.CreateManual("https://mutated.example/", "Mutated", "New folder", "", []));

        await repo.RestoreLibraryAsync(backup);

        var folders = await repo.GetFoldersAsync();
        var links = await repo.GetLinksAsync();
        Assert.Equal(5, folders.Count);
        Assert.Equal(2, links.Count);
        Assert.Contains(folders, f => f.Path == "Work / Projects / Deep");
        Assert.Contains(folders, f => f.Path == "Work / Empty sub");
        Assert.Contains(folders, f => f.Path == "Reading");
        Assert.DoesNotContain(links, l => l.Url.Contains("mutated", StringComparison.Ordinal));

        var repoLink = links.Single(l => l.Url == "https://github.com/octo/hello");
        Assert.Equal("Hello repo", repoLink.Title);
        Assert.True(repoLink.IsFavorite);
        Assert.Equal(1234, repoLink.GitHubStars);
        Assert.Equal("A friendly greeting tool.", repoLink.Summary);
        Assert.Equal("工具", repoLink.Category);
        Assert.Equal(AnalysisStatus.Done, repoLink.AnalysisStatus);
        Assert.Equal("Work / Projects / Deep", repoLink.FolderPath);
        Assert.Contains("manual-tag", repoLink.Tags);
        Assert.Contains("greeting", repoLink.Tags);
        Assert.Contains("cli", repoLink.Tags);

        // Tag sources were preserved: manual/imported/github survive a re-analysis, only LLM tags change.
        await repo.UpdateAnalysisSuccessAsync(repoLink.Id, "Updated", "工具", ["fresh-llm"], "Test", "model");
        var after = await repo.GetLinkAsync(repoLink.Id);
        Assert.NotNull(after);
        Assert.Contains("manual-tag", after!.Tags);
        Assert.Contains("github", after.Tags);
        Assert.Contains("fresh-llm", after.Tags);
        Assert.DoesNotContain("greeting", after.Tags);
    }

    [Fact]
    public async Task Snapshots_ListRestoreExportAndDelete_Work()
    {
        using var temp = new TempDirectory();
        var (repo, _) = await CreateSeededAsync(temp);
        var snapshotsDir = Path.Combine(temp.Path, "snapshots");
        var service = new BackupService(repo, snapshotsDir, "test");

        var created = await service.CreateSnapshotAsync("Manual snapshot", "manual");
        Assert.Equal(2, created.LinkCount);
        Assert.Equal(5, created.FolderCount);
        Assert.EndsWith(".json.gz", created.FilePath);
        Assert.True(File.Exists(created.FilePath));
        var compressedHeader = await File.ReadAllBytesAsync(created.FilePath);
        Assert.Equal(0x1F, compressedHeader[0]);
        Assert.Equal(0x8B, compressedHeader[1]);

        var listed = await service.ListSnapshotsAsync();
        var single = Assert.Single(listed);
        Assert.Equal(created.Id, single.Id);
        Assert.Equal("Manual snapshot", single.Label);
        Assert.Equal("manual", single.Kind);
        Assert.Equal(2, single.LinkCount);

        // Change the library, then restore the time slice.
        var ids = (await repo.GetLinksAsync()).Select(l => l.Id).ToList();
        await repo.DeleteLinksAsync(ids);
        await repo.AddLinkAsync(LinkFactory.CreateManual("https://later.example/", "Later", "", "", []));
        Assert.Single(await repo.GetLinksAsync());

        // Exporting a snapshot yields a regular restorable backup file.
        var exported = Path.Combine(temp.Path, "exported-snapshot.json");
        await service.ExportSnapshotAsync(created.Id, exported);
        var exportedBackup = await service.ReadBackupFileAsync(exported);
        Assert.Equal(2, exportedBackup.Links.Count);

        await service.RestoreSnapshotAsync(created.Id);
        var restored = await repo.GetLinksAsync();
        Assert.Equal(2, restored.Count);
        Assert.Contains(restored, l => l.Url == "https://github.com/octo/hello");
        Assert.DoesNotContain(restored, l => l.Url.Contains("later", StringComparison.Ordinal));

        await service.DeleteSnapshotAsync(created.Id);
        Assert.Empty(await service.ListSnapshotsAsync());
        Assert.False(File.Exists(created.FilePath));
        Assert.False(File.Exists(created.FilePath + ".meta"));
    }

    [Fact]
    public async Task SnapshotSidecars_KeepLegacySnapshotsReadableAndPruneAutomaticOnly()
    {
        using var temp = new TempDirectory();
        var (repo, _) = await CreateSeededAsync(temp);
        var snapshotsDir = Path.Combine(temp.Path, "snapshots");
        var service = new BackupService(repo, snapshotsDir, "test");

        var manual = await service.CreateSnapshotAsync("Keep me", "manual");
        Assert.True(File.Exists(manual.FilePath + ".meta"));
        for (var i = 0; i < 32; i++)
            await service.CreateSafetySnapshotAsync($"Auto {i}", "auto-delete");

        var listed = await service.ListSnapshotsAsync();
        Assert.Equal(31, listed.Count); // 30 newest automatic snapshots plus the manual one
        Assert.Equal(30, listed.Count(s => s.Kind == "auto-delete"));
        Assert.Contains(listed, s => s.Id == manual.Id);
        Assert.All(listed, s => Assert.Equal(2, s.LinkCount));

        // Simulate snapshots created before sidecars existed: header parsing must still list them.
        foreach (var metaPath in Directory.EnumerateFiles(snapshotsDir, "*.meta"))
            File.Delete(metaPath);
        var legacyListed = await service.ListSnapshotsAsync();
        Assert.Equal(31, legacyListed.Count);
        Assert.Contains(legacyListed, s => s.Id == manual.Id && s.Label == "Keep me");
        Assert.True(Directory.EnumerateFiles(snapshotsDir, "*.meta").Any());
    }

    [Fact]
    public async Task EnsureDailySnapshot_DetectsLegacyDailySnapshotWithoutSidecar()
    {
        using var temp = new TempDirectory();
        var (repo, _) = await CreateSeededAsync(temp);
        var snapshotsDir = Path.Combine(temp.Path, "snapshots");
        var service = new BackupService(repo, snapshotsDir, "test");

        var daily = await service.CreateSafetySnapshotAsync("Daily", "auto-daily");
        Assert.NotNull(daily);
        File.Delete(daily!.FilePath + ".meta");
        var before = CountSnapshotFiles(snapshotsDir);

        await service.EnsureDailySnapshotAsync("Daily");

        Assert.Equal(before, CountSnapshotFiles(snapshotsDir));
    }

    private static int CountSnapshotFiles(string directory)
        => Directory.EnumerateFiles(directory)
            .Count(path => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                           path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task Snapshots_AreCompressed_AndLegacyPlainJsonSnapshotsMigrateCleanly()
    {
        using var temp = new TempDirectory();
        var (repo, _) = await CreateSeededAsync(temp);
        var snapshotsDir = Path.Combine(temp.Path, "snapshots");
        var service = new BackupService(repo, snapshotsDir, "test");

        var created = await service.CreateSnapshotAsync("Compressed", "manual");
        Assert.EndsWith(".json.gz", created.FilePath);
        var exportPath = Path.Combine(temp.Path, "exported.json");
        await service.ExportSnapshotAsync(created.Id, exportPath);
        Assert.True(new FileInfo(created.FilePath).Length < new FileInfo(exportPath).Length);
        Assert.Equal(2, (await service.ReadSnapshotAsync(created.Id)).Links.Count);

        // Simulate a snapshot written by an older version (plain .json) and verify both reading
        // and in-place background migration to the compressed format.
        var legacyPath = Path.Combine(snapshotsDir, "legacy-snapshot.json");
        await service.ExportBackupAsync(legacyPath);
        var listed = await service.ListSnapshotsAsync();
        Assert.Contains(listed, s => s.Id == "legacy-snapshot" && s.LinkCount == 2);
        Assert.Equal(2, (await service.ReadSnapshotAsync("legacy-snapshot")).Links.Count);

        var converted = await service.MigrateLegacySnapshotsAsync();

        Assert.Equal(1, converted);
        Assert.False(File.Exists(legacyPath));
        Assert.True(File.Exists(legacyPath + ".gz"));
        var afterMigration = await service.ListSnapshotsAsync();
        Assert.Contains(afterMigration, s => s.Id == "legacy-snapshot" && s.LinkCount == 2);
        Assert.Equal(2, (await service.ReadSnapshotAsync("legacy-snapshot")).Links.Count);
        Assert.Equal(0, await service.MigrateLegacySnapshotsAsync());
    }

    [Fact]
    public async Task SafetyAndDailySnapshots_SkipEmptyLibrary_AndDailyIsCreatedOnce()
    {
        using var temp = new TempDirectory();
        var dbPath = Path.Combine(temp.Path, "kumoa.db");
        var repo = new LinkRepository(dbPath);
        await repo.InitializeAsync();
        var service = new BackupService(repo, Path.Combine(temp.Path, "snapshots"), "test");

        Assert.Null(await service.CreateSafetySnapshotAsync("Before", "auto-import"));
        Assert.Empty(await service.ListSnapshotsAsync());

        await repo.ImportAsync(
            [new BookmarkEntry { Url = "https://example.com/", Title = "Example", FolderPath = "F", FolderSegments = ["F"] }],
            [Folder("F", 0)]);

        await service.EnsureDailySnapshotAsync("Daily");
        await service.EnsureDailySnapshotAsync("Daily");
        await service.CreateSafetySnapshotAsync("Before delete", "auto-delete");

        var snapshots = await service.ListSnapshotsAsync();
        Assert.Equal(2, snapshots.Count);
        Assert.Single(snapshots, s => s.Kind == "auto-daily");
        Assert.Single(snapshots, s => s.Kind == "auto-delete");
    }

    [Fact]
    public async Task BackupFile_ExportImport_RestoresLibrary_AndRejectsUnsupportedFormat()
    {
        using var temp = new TempDirectory();
        var (repo, _) = await CreateSeededAsync(temp);
        var service = new BackupService(repo, Path.Combine(temp.Path, "snapshots"), "test");
        var backupPath = Path.Combine(temp.Path, "backup.json");

        await service.ExportBackupAsync(backupPath);
        Assert.True(File.Exists(backupPath));
        var rawBackup = await File.ReadAllTextAsync(backupPath);
        Assert.DoesNotContain("\"displayTitle\"", rawBackup);
        Assert.DoesNotContain("\"hasGitHubRepo\"", rawBackup);
        var read = await service.ReadBackupFileAsync(backupPath);
        Assert.Equal("export", read.Kind);
        Assert.Equal(2, read.Links.Count);
        Assert.Equal(5, read.Folders.Count);

        await repo.DeleteLinksAsync((await repo.GetLinksAsync()).Select(l => l.Id).ToList());
        await service.RestoreBackupAsync(read);
        Assert.Equal(2, (await repo.GetLinksAsync()).Count);
        Assert.Equal(5, (await repo.GetFoldersAsync()).Count);

        var badPath = Path.Combine(temp.Path, "bad.json");
        await File.WriteAllTextAsync(badPath, "{\"formatVersion\": 99}");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ReadBackupFileAsync(badPath));
    }

    [Fact]
    public async Task HtmlExport_CanBeReimportedWithFoldersEmptyFoldersOrderAndTags()
    {
        using var temp = new TempDirectory();
        var (repo, _) = await CreateSeededAsync(temp);
        var service = new BackupService(repo, Path.Combine(temp.Path, "snapshots"), "test");
        var htmlPath = Path.Combine(temp.Path, "export.html");

        await service.ExportBookmarksHtmlAsync(htmlPath);
        var html = await File.ReadAllTextAsync(htmlPath);
        Assert.Contains("NETSCAPE-Bookmark-file-1", html);
        Assert.Contains("Empty sub", html);

        var parsed = await BookmarkParser.ParseFileAsync(htmlPath);
        Assert.Equal(2, parsed.Entries.Count);
        var deepEntry = parsed.Entries.Single(e => e.Url.Contains("octo/hello", StringComparison.Ordinal));
        var rootEntry = parsed.Entries.Single(e => e.Url.Contains("article", StringComparison.Ordinal));
        Assert.Equal(["Work", "Projects", "Deep"], deepEntry.FolderSegments);
        Assert.Equal(["Work"], rootEntry.FolderSegments);
        Assert.Contains("manual-tag", deepEntry.Tags);
        Assert.Equal([0, 1], parsed.Entries.Select(e => e.SortOrder));
        Assert.Contains(parsed.Folders, f => f.Name == "Reading" && f.Children.Count == 0);
        var work = parsed.Folders.Single(f => f.Name == "Work");
        Assert.Contains(work.Children, f => f.Name == "Empty sub" && f.Children.Count == 0);
        Assert.Equal(["Empty sub", "Projects"], work.Children.Select(f => f.Name));
    }
}
