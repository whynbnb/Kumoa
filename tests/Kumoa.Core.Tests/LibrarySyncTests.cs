using System.Text.Json;
using Kumoa.Core.Configuration;
using Kumoa.Core.Models;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;

namespace Kumoa.Core.Tests;

public class LibrarySyncTests
{
    private sealed class SyncDevice
    {
        public SyncDevice(string root, string name)
        {
            Paths = new AppPaths(Path.Combine(root, name));
            Repository = new LinkRepository(Paths.DatabasePath);
            Backup = new BackupService(Repository, Paths.SnapshotsDirectory, "test");
            Sync = new LibrarySyncService(Paths, Repository, Backup, "test");
        }

        public AppPaths Paths { get; }
        public LinkRepository Repository { get; }
        public BackupService Backup { get; }
        public LibrarySyncService Sync { get; }

        public async Task InitializeAsync()
        {
            await Repository.InitializeAsync();
        }

        public async Task<LinkRecord> AddLinkAsync(
            string url,
            string title,
            string folder = "",
            string description = "",
            params string[] tags)
        {
            var link = LinkFactory.CreateManual(url, title, folder, description, tags);
            await Repository.AddLinkAsync(link);
            var stored = await Repository.GetLinkAsync(link.Id);
            return stored ?? link;
        }
    }

    private static LibrarySyncTargetConfig FolderConfig(string path)
        => new(LibrarySyncTargetKinds.Folder, path);

    private static async Task<(TempDirectory Temp, string Shared, SyncDevice A, SyncDevice B)> CreatePairAsync()
    {
        var temp = new TempDirectory();
        var shared = Path.Combine(temp.Path, "shared-sync");
        Directory.CreateDirectory(shared);
        var a = new SyncDevice(temp.Path, "device-a");
        var b = new SyncDevice(temp.Path, "device-b");
        await a.InitializeAsync();
        await b.InitializeAsync();
        return (temp, shared, a, b);
    }

    private static LibrarySyncMarker ReadMarker(string shared)
    {
        var json = File.ReadAllText(Path.Combine(shared, LibrarySyncService.MarkerFileName));
        return JsonSerializer.Deserialize<LibrarySyncMarker>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    [Fact]
    public async Task FirstSync_WritesVersionMarkerAndLibrary_ThenBecomesUpToDate()
    {
        using var temp = new TempDirectory();
        var shared = Path.Combine(temp.Path, "shared");
        Directory.CreateDirectory(shared);
        var device = new SyncDevice(temp.Path, "device-a");
        await device.InitializeAsync();
        await device.AddLinkAsync("https://example.com/one", "One", "Work", tags: ["tag-a"]);
        await device.AddLinkAsync("https://example.com/two", "Two");

        var result = await device.Sync.SyncAsync(FolderConfig(shared));

        Assert.Equal(LibrarySyncAction.Initialized, result.Action);
        Assert.Equal(1, result.SyncVersion);
        Assert.False(result.RestoredLocal);
        Assert.Equal(2, result.LinkCount);
        Assert.Equal(1, result.FolderCount);
        Assert.True(File.Exists(Path.Combine(shared, LibrarySyncService.MarkerFileName)));
        Assert.True(File.Exists(Path.Combine(shared, LibrarySyncService.LibraryFileName)));

        var marker = ReadMarker(shared);
        Assert.Equal(LibrarySyncService.MarkerFormatVersion, marker.FormatVersion);
        Assert.Equal(1, marker.LibraryFormatVersion);
        Assert.Equal(1, marker.SyncVersion);
        Assert.Equal(2, marker.LinkCount);
        Assert.Equal(1, marker.FolderCount);
        Assert.False(string.IsNullOrWhiteSpace(marker.DeviceId));
        Assert.False(string.IsNullOrWhiteSpace(marker.DeviceName));
        Assert.Equal("test", marker.AppVersion);
        Assert.Equal(LibrarySyncService.LibraryFileName, marker.LibraryFile);

        var payload = await File.ReadAllBytesAsync(Path.Combine(shared, LibrarySyncService.LibraryFileName));
        Assert.Equal(0x1F, payload[0]);
        Assert.Equal(0x8B, payload[1]);
        Assert.Equal(LibraryBackupCodec.Sha256Hex(payload), marker.Checksum);
        Assert.Equal(payload.LongLength, marker.LibraryBytes);

        var state = await device.Sync.LoadStateAsync();
        Assert.Equal(1, state.SyncVersion);
        Assert.Equal("Initialized", state.LastAction);
        Assert.True(File.Exists(device.Paths.LibrarySyncStatePath));
        Assert.True(File.Exists(device.Paths.LibrarySyncBasePath));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(device.Paths.LibrarySyncStatePath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(device.Paths.LibrarySyncBasePath));
        }

        var again = await device.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.UpToDate, again.Action);
        Assert.Equal(1, again.SyncVersion);
        Assert.False(again.RestoredLocal);
    }

    [Fact]
    public async Task SecondDevice_PullsInitialLibrary_PushAndPullAdvanceSyncVersion()
    {
        var (temp, shared, a, b) = await CreatePairAsync();
        using var _ = temp;
        await a.AddLinkAsync("https://example.com/base", "Base", "Reading", tags: ["base"]);

        var init = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Initialized, init.Action);

        var bPull = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pulled, bPull.Action);
        Assert.Equal(1, bPull.SyncVersion);
        Assert.True(bPull.RestoredLocal);
        var bLinks = await b.Repository.GetLinksAsync();
        Assert.Single(bLinks);
        Assert.Equal("Base", bLinks[0].Title);
        Assert.Equal("Reading", bLinks[0].FolderPath);
        // B had an empty library before the first pull, so no safety snapshot was needed.
        Assert.Empty(await b.Backup.ListSnapshotsAsync());

        await a.AddLinkAsync("https://example.com/second", "Second", tags: ["new"]);
        var aPush = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pushed, aPush.Action);
        Assert.Equal(2, aPush.SyncVersion);
        Assert.Equal(2, ReadMarker(shared).SyncVersion);
        Assert.Equal(2, ReadMarker(shared).LinkCount);

        var bSecondPull = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pulled, bSecondPull.Action);
        Assert.Equal(2, bSecondPull.SyncVersion);
        Assert.True(bSecondPull.RestoredLocal);
        Assert.Equal(1, bSecondPull.Changes.LinksAdded);
        var snapshots = await b.Backup.ListSnapshotsAsync();
        var safety = Assert.Single(snapshots);
        Assert.Equal("auto-sync", safety.Kind);
        Assert.Equal(1, safety.LinkCount);

        var afterPull = await b.Repository.GetLinksAsync();
        Assert.Equal(2, afterPull.Count);
        Assert.Contains(afterPull, l => l.Url == "https://example.com/second" && l.Tags.Contains("new"));

        var bUpToDate = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.UpToDate, bUpToDate.Action);
        Assert.Equal(2, bUpToDate.SyncVersion);

        var aUpToDate = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.UpToDate, aUpToDate.Action);
        Assert.Equal(2, aUpToDate.SyncVersion);
    }

    [Fact]
    public async Task ConcurrentEdits_AreMergedWithoutLosingLinksTagsFoldersOrVirtualMemberships()
    {
        var (temp, shared, a, b) = await CreatePairAsync();
        using var _ = temp;
        var baseLink = await a.AddLinkAsync("https://example.com/shared", "Shared", "Common", tags: ["base"]);
        await a.Sync.SyncAsync(FolderConfig(shared));
        await b.Sync.SyncAsync(FolderConfig(shared));
        var bBaseLink = (await b.Repository.GetLinksAsync()).Single();

        // Device A edits the shared link and adds a new folder/link.
        await a.Repository.UpdateAnalysisSuccessAsync(baseLink.Id, "Summary from A", "Tools", ["ai-a"], "P", "M");
        await a.Repository.AddTagsToLinksAsync([baseLink.Id], ["manual-a"]);
        var aNew = await a.AddLinkAsync("https://example.com/from-a", "From A", "Folder A", tags: ["tag-a"]);
        Assert.NotNull(aNew);

        // Device B edits the same shared link differently and adds its own folder, link and virtual folder.
        await b.Repository.SetFavoriteAsync(bBaseLink.Id, true);
        await b.Repository.AddTagsToLinksAsync([bBaseLink.Id], ["manual-b"]);
        var bNew = await b.AddLinkAsync("https://example.com/from-b", "From B", "Folder B", tags: ["tag-b"]);
        var vf = await b.Repository.AddVirtualFolderAsync(null, "B Virtual");
        await b.Repository.AddLinksToVirtualFolderAsync(vf.Id, [bBaseLink.Id, bNew.Id]);

        var aPush = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pushed, aPush.Action);
        Assert.Equal(2, aPush.SyncVersion);

        var bMerge = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Merged, bMerge.Action);
        Assert.Equal(3, bMerge.SyncVersion);
        Assert.True(bMerge.RestoredLocal);
        Assert.True(bMerge.Conflicts >= 1); // shared link changed differently on both sides
        Assert.Equal(3, ReadMarker(shared).LinkCount);

        var mergedLinks = await b.Repository.GetLinksAsync();
        Assert.Equal(3, mergedLinks.Count);
        var mergedShared = mergedLinks.Single(l => l.Url == "https://example.com/shared");
        Assert.True(mergedShared.IsFavorite);
        Assert.Equal("Summary from A", mergedShared.Summary);
        Assert.Contains("manual-a", mergedShared.Tags);
        Assert.Contains("manual-b", mergedShared.Tags);
        Assert.Contains(mergedLinks, l => l.Url == "https://example.com/from-a");
        Assert.Contains(mergedLinks, l => l.Url == "https://example.com/from-b");
        var mergedFolders = await b.Repository.GetFoldersAsync();
        Assert.Contains(mergedFolders, f => f.Path == "Folder A");
        Assert.Contains(mergedFolders, f => f.Path == "Folder B");
        var mergedVirtual = await b.Repository.GetVirtualFoldersAsync();
        var bVirtual = Assert.Single(mergedVirtual);
        Assert.Equal("B Virtual", bVirtual.Name);
        var membershipCount = (await b.Repository.GetLinksAsync())
            .Count(l => l.VirtualFolderIds.Contains(bVirtual.Id));
        Assert.Equal(2, membershipCount);
        var referenced = mergedLinks.Single(l => l.Id == mergedShared.Id);
        Assert.True(referenced.ReferenceCount >= 2);
        Assert.True(referenced.IsVirtual);

        // A catches up by pulling the merged version.
        var aPull = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pulled, aPull.Action);
        Assert.Equal(3, aPull.SyncVersion);
        Assert.Equal(3, (await a.Repository.GetLinksAsync()).Count);
        Assert.Single(await a.Repository.GetVirtualFoldersAsync());
    }

    [Fact]
    public async Task DeletionPropagates_AndModifiedSideWinsOverConcurrentDelete()
    {
        var (temp, shared, a, b) = await CreatePairAsync();
        using var _ = temp;
        var one = await a.AddLinkAsync("https://example.com/delete-me", "Delete me");
        var two = await a.AddLinkAsync("https://example.com/keep-me", "Keep me");
        await a.Sync.SyncAsync(FolderConfig(shared));
        await b.Sync.SyncAsync(FolderConfig(shared));

        // A deletes both; B modifies the second one before syncing.
        await a.Repository.DeleteLinksAsync([one.Id, two.Id]);
        var aPush = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pushed, aPush.Action);
        Assert.Equal(0, ReadMarker(shared).LinkCount);

        var bKeep = (await b.Repository.GetLinksAsync()).Single(l => l.Url == "https://example.com/keep-me");
        await b.Repository.SetFavoriteAsync(bKeep.Id, true);
        var bMerge = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Merged, bMerge.Action);
        Assert.True(bMerge.Conflicts >= 1);

        var merged = await b.Repository.GetLinksAsync();
        var kept = Assert.Single(merged);
        Assert.Equal("https://example.com/keep-me", kept.Url);
        Assert.True(kept.IsFavorite);
        Assert.Equal(1, ReadMarker(shared).LinkCount);

        // A pulls the resurrected link and drops the other one.
        var aPull = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pulled, aPull.Action);
        var aLinks = await a.Repository.GetLinksAsync();
        Assert.Single(aLinks);
        Assert.Equal("https://example.com/keep-me", aLinks[0].Url);
    }

    [Fact]
    public async Task DuplicateUrlsWithDifferentIds_AreFoldedDuringMerge()
    {
        var (temp, shared, a, b) = await CreatePairAsync();
        using var _ = temp;
        await a.Sync.SyncAsync(FolderConfig(shared)); // initialize an empty marker
        await b.Sync.SyncAsync(FolderConfig(shared)); // B has the empty library as base

        await a.AddLinkAsync("https://duplicate.example/page", "From A", tags: ["a"]);
        await b.AddLinkAsync("https://duplicate.example/page", "From B", tags: ["b"]);

        var aPush = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pushed, aPush.Action);
        Assert.Equal(2, aPush.SyncVersion);

        var bMerge = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Merged, bMerge.Action);
        Assert.Equal(1, bMerge.Changes.DuplicatesMerged);
        Assert.Single(await b.Repository.GetLinksAsync());
        var marker = ReadMarker(shared);
        Assert.Equal(1, marker.LinkCount);
        var mergedLink = Assert.Single(await b.Repository.GetLinksAsync());
        Assert.Contains("a", mergedLink.Tags);
        Assert.Contains("b", mergedLink.Tags);
    }

    [Fact]
    public async Task Probe_ReportsMarkerAndWhetherLocalMatches()
    {
        using var temp = new TempDirectory();
        var shared = Path.Combine(temp.Path, "shared");
        Directory.CreateDirectory(shared);
        var device = new SyncDevice(temp.Path, "device-a");
        await device.InitializeAsync();
        await device.AddLinkAsync("https://example.com/", "Example");

        var before = await device.Sync.ProbeAsync(FolderConfig(shared));
        Assert.False(before.HasMarker);
        Assert.Null(before.Marker);
        Assert.Equal(1, before.LocalLinkCount);
        Assert.False(before.LocalMatchesRemote);

        await device.Sync.SyncAsync(FolderConfig(shared));
        var after = await device.Sync.ProbeAsync(FolderConfig(shared));
        Assert.True(after.HasMarker);
        Assert.Equal(1, after.Marker!.SyncVersion);
        Assert.True(after.LocalMatchesRemote);
    }

    [Fact]
    public async Task MarkerAndPayloadValidation_RejectsCorruptOrIncompatibleTargets()
    {
        using var temp = new TempDirectory();
        var shared = Path.Combine(temp.Path, "shared");
        Directory.CreateDirectory(shared);
        var device = new SyncDevice(temp.Path, "device-a");
        await device.InitializeAsync();
        await device.AddLinkAsync("https://example.com/", "Example");
        await device.Sync.SyncAsync(FolderConfig(shared));
        var config = FolderConfig(shared);

        var markerPath = Path.Combine(shared, LibrarySyncService.MarkerFileName);
        var libraryPath = Path.Combine(shared, LibrarySyncService.LibraryFileName);
        var goodMarker = await File.ReadAllTextAsync(markerPath);
        var goodLibrary = await File.ReadAllBytesAsync(libraryPath);

        // Library without marker is rejected rather than overwritten.
        File.Delete(markerPath);
        var missing = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.SyncAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.MissingMarker, missing.Code);
        var probeMissing = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.ProbeAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.MissingMarker, probeMissing.Code);

        // Marker pointing at a missing library.
        await File.WriteAllTextAsync(markerPath, goodMarker);
        File.Delete(libraryPath);
        var noLibrary = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.SyncAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.MissingLibrary, noLibrary.Code);

        // Checksum mismatch detects corruption.
        var corrupted = (byte[])goodLibrary.Clone();
        corrupted[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(libraryPath, corrupted);
        var corrupt = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.SyncAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.CorruptLibrary, corrupt.Code);

        // Future marker format version is rejected.
        await File.WriteAllBytesAsync(libraryPath, goodLibrary);
        var future = JsonSerializer.Deserialize<LibrarySyncMarker>(goodMarker, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        future.FormatVersion = 2;
        await File.WriteAllTextAsync(markerPath, JsonSerializer.Serialize(future, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var unsupported = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.SyncAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.UnsupportedMarker, unsupported.Code);

        // A marker with a traversal/other library filename is rejected.
        future.FormatVersion = 1;
        future.LibraryFile = "../outside.json";
        await File.WriteAllTextAsync(markerPath, JsonSerializer.Serialize(future, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var badFile = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.SyncAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.UnsupportedMarker, badFile.Code);
    }

    [Fact]
    public async Task SwitchingTarget_ResetsBaseAndMergesIntoTargetSafely()
    {
        using var temp = new TempDirectory();
        var shared1 = Path.Combine(temp.Path, "shared-1");
        var shared2 = Path.Combine(temp.Path, "shared-2");
        Directory.CreateDirectory(shared1);
        Directory.CreateDirectory(shared2);
        var a = new SyncDevice(temp.Path, "device-a");
        var b = new SyncDevice(temp.Path, "device-b");
        await a.InitializeAsync();
        await b.InitializeAsync();

        await a.AddLinkAsync("https://example.com/a", "A");
        await a.Sync.SyncAsync(FolderConfig(shared1)); // base1 has A
        await a.AddLinkAsync("https://example.com/b", "B");
        await a.Sync.SyncAsync(FolderConfig(shared1)); // base1 has A+B

        // B populates shared-2 independently.
        await b.AddLinkAsync("https://example.com/c", "C");
        await b.Sync.SyncAsync(FolderConfig(shared2)); // shared-2 v1 has C

        // A switches targets to shared-2: no matching base, union merge keeps A/B/C.
        var result = await a.Sync.SyncAsync(FolderConfig(shared2));
        Assert.Equal(LibrarySyncAction.Merged, result.Action);
        Assert.Equal(2, result.SyncVersion);
        var links = await a.Repository.GetLinksAsync();
        Assert.Equal(3, links.Count);
        Assert.Contains(links, l => l.Url == "https://example.com/a");
        Assert.Contains(links, l => l.Url == "https://example.com/b");
        Assert.Contains(links, l => l.Url == "https://example.com/c");
        Assert.Equal(3, ReadMarker(shared2).LinkCount);
    }

    [Fact]
    public void SettingsStore_RoundTripsLibrarySyncSettings_EncryptsSmbPassword_AndEncryptedConfigBundleIncludesThem()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new SettingsStore(paths);
        var settings = new SettingsModel
        {
            Language = "en-US",
            LibrarySyncKind = LibrarySyncTargetKinds.Smb,
            LibrarySyncPath = "smb://nas.local/bookmarks/Kumoa",
            LibrarySyncSmbDomain = "WORKGROUP",
            LibrarySyncSmbUsername = "alice",
            LibrarySyncSmbPassword = "super-secret-smb-password",
        };

        store.SaveSettings(settings);
        var raw = File.ReadAllText(paths.SettingsPath);
        Assert.DoesNotContain("super-secret-smb-password", raw);
        Assert.Contains("enc:v1:", raw);

        var loaded = store.LoadSettings();
        Assert.Equal(LibrarySyncTargetKinds.Smb, loaded.LibrarySyncKind);
        Assert.Equal("smb://nas.local/bookmarks/Kumoa", loaded.LibrarySyncPath);
        Assert.Equal("WORKGROUP", loaded.LibrarySyncSmbDomain);
        Assert.Equal("alice", loaded.LibrarySyncSmbUsername);
        Assert.Equal("super-secret-smb-password", loaded.LibrarySyncSmbPassword);

        // Sync targets and SMB credentials are included in the master-lock encrypted config export.
        const string masterPassword = "master-lock-password";
        var json = ConfigBundleService.ExportEncrypted(settings, new ProviderStore(), masterPassword, "1.0");
        Assert.True(ConfigBundleService.IsEncrypted(json));
        Assert.DoesNotContain("nas.local", json);
        Assert.DoesNotContain("super-secret-smb-password", json);
        Assert.DoesNotContain("alice", json);
        Assert.DoesNotContain("WORKGROUP", json);
        var bundle = ConfigBundleService.Parse(json, masterPassword);
        Assert.True(bundle.IsEncrypted);
        Assert.Equal(LibrarySyncTargetKinds.Smb, bundle.Settings.LibrarySyncKind);
        Assert.Equal("smb://nas.local/bookmarks/Kumoa", bundle.Settings.LibrarySyncPath);
        Assert.Equal("WORKGROUP", bundle.Settings.LibrarySyncSmbDomain);
        Assert.Equal("alice", bundle.Settings.LibrarySyncSmbUsername);
        Assert.Equal("super-secret-smb-password", bundle.Settings.LibrarySyncSmbPassword);

        var config = LibrarySyncTargetConfig.FromSettings(loaded);
        Assert.Equal(LibrarySyncTargetKinds.Smb, config.Kind);
        Assert.Equal("super-secret-smb-password", config.SmbPassword);
    }

    [Fact]
    public void SmbAddressParser_AcceptsUrlAndUnc_AndRejectsUnsafeOrUnsupportedAddresses()
    {
        Assert.True(SmbAddressParser.TryParse("smb://nas.local/bookmarks/Kumoa/Sync", out var loc, out _));
        Assert.Equal("nas.local", loc!.Host);
        Assert.Equal("bookmarks", loc.Share);
        Assert.Equal("Kumoa/Sync", loc.BasePath);
        Assert.Equal(["Kumoa", "Sync"], loc.BaseSegments);

        Assert.True(SmbAddressParser.TryParse(@"\\192.168.1.20\share\Kumoa", out var unc, out _));
        Assert.Equal("192.168.1.20", unc!.Host);
        Assert.Equal("share", unc.Share);
        Assert.Equal("Kumoa", unc.BasePath);
        Assert.Equal(["Kumoa"], unc.BaseSegments);

        Assert.True(SmbAddressParser.TryParse("smb://server/share", out var root, out _));
        Assert.Empty(root!.BaseSegments);

        Assert.False(SmbAddressParser.TryParse("", out _, out _));
        Assert.False(SmbAddressParser.TryParse("http://server/share", out _, out _));
        Assert.False(SmbAddressParser.TryParse("smb://server", out _, out _));
        Assert.False(SmbAddressParser.TryParse("smb://user:pass@server/share", out _, out _));
        Assert.False(SmbAddressParser.TryParse("smb://server:446/share", out _, out _));
        Assert.False(SmbAddressParser.TryParse(@"\\server\share\..\escape", out _, out _));

        var bad = Assert.Throws<LibrarySyncException>(() =>
            new SmbLibrarySyncTarget(new LibrarySyncTargetConfig(LibrarySyncTargetKinds.Smb, "http://server/share")));
        Assert.Equal(LibrarySyncErrorCodes.SmbInvalidAddress, bad.Code);

        var target = new SmbLibrarySyncTarget(new LibrarySyncTargetConfig(
            LibrarySyncTargetKinds.Smb, "smb://nas.local/share/Kumoa", "DOM", "alice", "pw"));
        Assert.Equal("smb://nas.local/share/Kumoa", target.DisplayLocation);
        var fingerprint = target.Fingerprint;
        Assert.Contains("smb://nas.local/share/kumoa", fingerprint);
        Assert.DoesNotContain("pw", fingerprint);
    }

    [Fact]
    public async Task LibrarySyncTargetFactory_ValidatesMissingPath()
    {
        var factory = new LibrarySyncTargetFactory();
        var ex = Assert.Throws<LibrarySyncException>(() => factory.Create(new LibrarySyncTargetConfig(LibrarySyncTargetKinds.Folder, "  ")));
        Assert.Equal(LibrarySyncErrorCodes.InvalidTarget, ex.Code);

        await using var holder = factory.Create(new LibrarySyncTargetConfig(LibrarySyncTargetKinds.Folder, "~/kumoa-sync-test"));
        Assert.Contains("folder:", holder.Fingerprint);
    }

    [Fact]
    public async Task VirtualOnlyLinksAndIncludeFlag_SurviveCompressionAndSync()
    {
        using var temp = new TempDirectory();
        var shared = Path.Combine(temp.Path, "shared");
        Directory.CreateDirectory(shared);
        var a = new SyncDevice(temp.Path, "device-a");
        var b = new SyncDevice(temp.Path, "device-b");
        await a.InitializeAsync();
        await b.InitializeAsync();

        var now = DateTimeOffset.UtcNow;
        var virtualFolder = new BackupVirtualFolder
        {
            Id = "vf-1",
            Name = "Included Virtual",
            IncludeInTotalsAndAnalysis = true,
            ImportedAtUtc = now,
        };
        var link = new LinkRecord
        {
            Id = "link-vf-1",
            Url = "https://example.com/virtual-only",
            NormalizedUrl = "https://example.com/virtual-only",
            Title = "Virtual only",
            Domain = "example.com",
            HasBaseReference = false,
            ReferenceCount = 1,
            Tags = ["virtual-tag"],
            ImportedAtUtc = now,
            CreatedAtUtc = now,
        };
        var backup = new LibraryBackup
        {
            FormatVersion = 1,
            VirtualFolders = [virtualFolder],
            VirtualFolderLinks =
            [
                new BackupVirtualFolderLink { VirtualFolderId = "vf-1", LinkId = "link-vf-1", RefCount = 1, AddedAtUtc = now },
            ],
            Links =
            [
                new BackupLink
                {
                    Link = link,
                    TagSources = [new BackupTagAssignment { Tag = "virtual-tag", Source = TagSources.Manual }],
                },
            ],
        };

        var roundTrip = LibraryBackupCodec.DecodeCompressed(LibraryBackupCodec.EncodeCompressed(backup));
        var decodedLink = Assert.Single(roundTrip.Links).Link;
        Assert.False(decodedLink.HasBaseReference);
        Assert.Equal(1, decodedLink.ReferenceCount);
        Assert.True(Assert.Single(roundTrip.VirtualFolders).IncludeInTotalsAndAnalysis);

        await a.Repository.RestoreLibraryAsync(LibraryBackupCodec.Clone(backup));
        var init = await a.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Initialized, init.Action);
        Assert.Equal(1, init.VirtualFolderCount);

        var pull = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.Pulled, pull.Action);
        var pulledLink = Assert.Single(await b.Repository.GetLinksAsync());
        Assert.False(pulledLink.HasBaseReference);
        Assert.True(pulledLink.IsVirtualOnly);
        Assert.Equal(1, pulledLink.ReferenceCount);
        Assert.True(pulledLink.IsVirtual);
        var pulledFolder = Assert.Single(await b.Repository.GetVirtualFoldersAsync());
        Assert.True(pulledFolder.IncludeInTotalsAndAnalysis);
        Assert.Equal("vf-1", pulledFolder.Id);

        var upToDate = await b.Sync.SyncAsync(FolderConfig(shared));
        Assert.Equal(LibrarySyncAction.UpToDate, upToDate.Action);
    }


    [Fact]
    public async Task MissingLocalPath_IsNeverAutoCreated_AndWorksAfterExternalCreateOrMount()
    {
        using var temp = new TempDirectory();
        var mountPath = Path.Combine(temp.Path, "Volumes", "999-unmounted", "data-bookmark-sync");
        var device = new SyncDevice(temp.Path, "device-a");
        await device.InitializeAsync();
        await device.AddLinkAsync("https://example.com/mounted", "Mounted");
        var config = FolderConfig(mountPath);

        var syncError = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.SyncAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.FolderUnavailable, syncError.Code);
        Assert.False(Directory.Exists(mountPath));
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "Volumes")));

        var probeError = await Assert.ThrowsAsync<LibrarySyncException>(() => device.Sync.ProbeAsync(config));
        Assert.Equal(LibrarySyncErrorCodes.FolderUnavailable, probeError.Code);
        Assert.False(Directory.Exists(mountPath));

        var failedState = await device.Sync.LoadStateAsync();
        Assert.False(string.IsNullOrWhiteSpace(failedState.LastError));

        // Simulate the user externally mounting / creating the path, then refreshing and syncing.
        Directory.CreateDirectory(mountPath);
        var refresh = await device.Sync.ProbeAsync(config);
        Assert.False(refresh.HasMarker);
        var refreshedState = await device.Sync.LoadStateAsync();
        Assert.Equal(string.Empty, refreshedState.LastError);

        var sync = await device.Sync.SyncAsync(config);
        Assert.Equal(LibrarySyncAction.Initialized, sync.Action);
        Assert.Equal(1, sync.SyncVersion);
        Assert.True(File.Exists(Path.Combine(mountPath, LibrarySyncService.MarkerFileName)));
        Assert.True(File.Exists(Path.Combine(mountPath, LibrarySyncService.LibraryFileName)));
    }
}
