using Kumoa.Core.Exporting;
using Kumoa.Core.Models;

namespace Kumoa.Core.Tests;

public class LinkExporterTests
{
    private static LinkRecord Link(string title, string url, string folder, params string[] tags) => new()
    {
        Title = title,
        Url = url,
        FolderPath = folder,
        Tags = [.. tags],
        Summary = "A \"quoted\", multi\nline summary",
        Description = "notes, with comma",
        Category = "Dev",
        CreatedAtUtc = new DateTimeOffset(2024, 5, 1, 10, 20, 30, TimeSpan.Zero),
    };

    [Fact]
    public void ToCsv_EscapesCommasQuotesAndNewlines()
    {
        var csv = LinkExporter.ToCsv(
        [
            Link("Hello, \"world\"", "https://example.com/a?x=1", "Dev / Tools", "dotnet", "cli"),
            Link("Plain", "https://example.com/b", ""),
        ]);

        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Title,Url,Folder,Tags,Category,Summary,Description,Favorite,Archived,Created", lines[0]);
        Assert.Equal(3, lines.Length); // header + two records (embedded \n stays inside the quoted summary)
        Assert.Contains("\"Hello, \"\"world\"\"\"", lines[1]);
        Assert.Contains("https://example.com/a?x=1", lines[1]);
        Assert.Contains(",Dev / Tools,dotnet; cli,Dev,", lines[1]);
        Assert.Contains("\"A \"\"quoted\"\", multi\nline summary\"", lines[1]);
        Assert.Contains("2024-05-01 10:20:30", lines[1]);
        Assert.EndsWith("false,false,2024-05-01 10:20:30", lines[2]);
    }

    [Fact]
    public void ToMarkdown_GroupsByFolderEscapesTitlesAndAddsTags()
    {
        var md = LinkExporter.ToMarkdown(
        [
            Link("Title [with] brackets", "https://example.com/a", "Reading", "news"),
            Link("Unfiled link", "https://example.com/b", ""),
            Link("Another", "https://example.com/c", "Reading"),
        ], "My Library", "Unfiled");

        Assert.StartsWith("# My Library", md);
        var readingIndex = md.IndexOf("## Reading", StringComparison.Ordinal);
        var unfiledIndex = md.IndexOf("## Unfiled", StringComparison.Ordinal);
        Assert.True(readingIndex >= 0 && unfiledIndex > readingIndex);
        Assert.Contains("- [Title \\[with\\] brackets](<https://example.com/a>) — A \"quoted\", multi line summary", md);
        Assert.Contains("  - `news`", md);
        Assert.Contains("- [Unfiled link](<https://example.com/b>)", md);
        Assert.True(md.IndexOf("Another", StringComparison.Ordinal) < unfiledIndex);
    }

    [Fact]
    public async Task BackupService_ExportsLinksToCsvAndMarkdownFiles()
    {
        using var temp = new TempDirectory();
        var repo = new Kumoa.Core.Storage.LinkRepository(Path.Combine(temp.Path, "kumoa.db"));
        await repo.InitializeAsync();
        var service = new Kumoa.Core.Services.BackupService(repo, Path.Combine(temp.Path, "snapshots"), "test");
        var links = new List<LinkRecord> { Link("One", "https://example.com/1", "Folder") };

        var csvPath = Path.Combine(temp.Path, "out.csv");
        var mdPath = Path.Combine(temp.Path, "out.md");
        await service.ExportLinksCsvAsync(csvPath, links);
        await service.ExportLinksMarkdownAsync(mdPath, links, "Title", "Unfiled");

        Assert.Contains("One", await File.ReadAllTextAsync(csvPath));
        Assert.Contains("## Folder", await File.ReadAllTextAsync(mdPath));
    }
}
