using Kumoa.Core.Models;
using Kumoa.Core.Parsing;

namespace Kumoa.Core.Tests;

public class BookmarkParserTests
{
    private const string ChromiumHtml = """
        <!DOCTYPE NETSCAPE-Bookmark-file-1>
        <META HTTP-EQUIV="Content-Type" CONTENT="text/html; charset=UTF-8">
        <TITLE>Bookmarks</TITLE><H1>Bookmarks</H1>
        <DL><p>
          <DT><H3 ADD_DATE="1700000000" PERSONAL_TOOLBAR_FOLDER="true">Bookmarks bar</H3>
          <DL><p>
            <DT><H3>Dev &amp; Tools</H3>
            <DL><p>
              <DT><A HREF="https://example.com/a?x=1&amp;y=2" ADD_DATE="1700000100" TAGS="csharp, dotnet,#csharp">A &amp; B &lt;Guide&gt;</A>
              <DT><A HREF="javascript:alert(1)">Ignore me</A>
              <DT><A HREF="https://github.com/octo/hello.git" ADD_DATE="1700000200">octo/hello</A>
            </DL><p>
            <DT><A HREF="https://example.com/">Root page</A>
          </DL><p>
        </DL><p>
        """;

    [Fact]
    public void ChromiumHtml_ParsesFoldersTagsDatesAndSkipsJavascriptUrls()
    {
        var result = BookmarkParser.Parse(ChromiumHtml, "bookmarks_12_19_26.html");

        Assert.Equal("Chromium", result.Browser);
        Assert.Equal("HTML", result.Format);
        Assert.Equal(3, result.Entries.Count);

        var first = result.Entries[0];
        Assert.Equal("A & B <Guide>", first.Title);
        Assert.Equal("https://example.com/a?x=1&y=2", first.Url);
        Assert.Equal("Bookmarks bar / Dev & Tools", first.FolderPath);
        Assert.Equal(["csharp", "dotnet"], first.Tags);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000100), first.AddedAtUtc);
        Assert.Equal("Chromium", first.SourceBrowser);
        Assert.Equal("bookmarks_12_19_26.html", first.SourceFile);

        Assert.Equal("Bookmarks bar / Dev & Tools", result.Entries[1].FolderPath);
        Assert.Equal("https://github.com/octo/hello.git", result.Entries[1].Url);
        Assert.Equal("Bookmarks bar", result.Entries[2].FolderPath);
    }

    [Fact]
    public void FirefoxHtml_DetectsFirefoxAndReadsLastCharsetTags()
    {
        const string html = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <META HTTP-EQUIV="Content-Type" CONTENT="text/html; charset=UTF-8">
            <H1>Bookmarks Menu</H1>
            <DL><p>
              <DT><H3 PERSONAL_TOOLBAR_FOLDER="true">Bookmarks Toolbar</H3>
              <DL><p>
                <DT><H3>Reading</H3>
                <DL><p>
                  <DT><A HREF="https://example.org/post" ADD_DATE="1700000300" LAST_CHARSET="UTF-8" ICON_URI="https://example.org/favicon.ico" TAGS="news,tech">Example Post</A>
                </DL><p>
              </DL><p>
            </DL><p>
            """;

        var result = BookmarkParser.Parse(html, "bookmarks.html");

        Assert.Equal("Firefox", result.Browser);
        var entry = Assert.Single(result.Entries);
        Assert.Equal("Bookmarks Toolbar / Reading", entry.FolderPath);
        Assert.Equal(["news", "tech"], entry.Tags);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000300), entry.AddedAtUtc);
    }

    [Fact]
    public void ChromiumJson_ParsesNestedFoldersAndWebKitDates()
    {
        const string json = """
            {
              "roots": {
                "bookmark_bar": {
                  "type": "folder", "name": "Bookmarks bar",
                  "children": [
                    { "type": "url", "name": "Direct", "url": "https://example.com/direct", "date_added": "13400000000000000" },
                    { "type": "folder", "name": "Learning", "children": [
                        { "type": "url", "name": "Nested", "url": "https://example.com/nested", "date_added": "13400000001000000" }
                    ] }
                  ]
                },
                "other": { "type": "folder", "name": "Other bookmarks", "children": [] }
              }
            }
            """;

        var result = BookmarkParser.Parse(json, "Bookmarks.json");

        Assert.Equal("Chromium", result.Browser);
        Assert.Equal("JSON", result.Format);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal("Bookmarks bar", result.Entries[0].FolderPath);
        Assert.Equal("Bookmarks bar / Learning", result.Entries[1].FolderPath);
        Assert.Equal(
            DateTimeOffset.FromUnixTimeMilliseconds((13400000000000000L - 11644473600000000L) / 1000),
            result.Entries[0].AddedAtUtc);
    }

    [Fact]
    public void FirefoxJsonBackup_ParsesContainersAndTags()
    {
        const string json = """
            {
              "guid": "root________", "title": "", "type": "text/x-moz-place-container",
              "children": [
                { "guid": "menu________", "title": "Bookmarks Menu", "type": "text/x-moz-place-container",
                  "children": [
                    { "guid": "aaaaaaaaaaaa", "title": "Rust Book", "type": "text/x-moz-place",
                      "uri": "https://doc.rust-lang.org/book/", "tags": "rust,book", "dateAdded": 1700000400000000 }
                  ]
                }
              ]
            }
            """;

        var result = BookmarkParser.Parse(json, "bookmarks-2026-12-19.json");

        Assert.Equal("Firefox", result.Browser);
        var entry = Assert.Single(result.Entries);
        Assert.Equal("https://doc.rust-lang.org/book/", entry.Url);
        Assert.Equal("Rust Book", entry.Title);
        Assert.Equal("Bookmarks Menu", entry.FolderPath);
        Assert.Equal(["rust", "book"], entry.Tags);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000400000), entry.AddedAtUtc);
    }

    [Fact]
    public void Html_PreservesDeepHierarchyEmptyFoldersAndSiblingOrder()
    {
        const string html = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <H1>Bookmarks</H1>
            <DL><p>
              <DT><H3>Alpha</H3>
              <DL><p>
                <DT><H3>Empty</H3>
                <DL><p></DL><p>
                <DT><H3>Level 1</H3>
                <DL><p>
                  <DT><A HREF="https://example.com/1">One</A>
                  <DT><H3>Level 2</H3>
                  <DL><p>
                    <DT><H3>Level 3</H3>
                    <DL><p>
                      <DT><A HREF="https://example.com/2">Two</A>
                    </DL><p>
                    <DT><A HREF="https://example.com/3">Three</A>
                  </DL><p>
                </DL><p>
              </DL><p>
              <DT><H3>Beta</H3>
              <DL><p>
                <DT><H3>Dev / Ops</H3>
                <DL><p>
                  <DT><A HREF="https://example.com/4">Four</A>
                </DL><p>
                <DT><H3>Empty beta</H3>
                <DL><p></DL><p>
              </DL><p>
            </DL><p>
            """;

        var result = BookmarkParser.Parse(html, "bookmarks.html");

        Assert.Equal(4, result.Entries.Count);
        Assert.Equal(["Alpha", "Level 1"], result.Entries[0].FolderSegments);
        Assert.Equal("Alpha / Level 1", result.Entries[0].FolderPath);
        Assert.Equal(0, result.Entries[0].SortOrder);
        Assert.Equal(["Alpha", "Level 1", "Level 2", "Level 3"], result.Entries[1].FolderSegments);
        Assert.Equal(1, result.Entries[1].SortOrder);
        Assert.Equal(["Alpha", "Level 1", "Level 2"], result.Entries[2].FolderSegments);
        Assert.Equal(2, result.Entries[2].SortOrder);
        Assert.Equal(["Beta", "Dev / Ops"], result.Entries[3].FolderSegments);
        Assert.Equal(3, result.Entries[3].SortOrder);

        Assert.Equal(["Alpha", "Beta"], result.Folders.Select(f => f.Name));
        Assert.Equal([0, 1], result.Folders.Select(f => f.SortOrder));
        var alpha = result.Folders[0];
        Assert.Equal(["Empty", "Level 1"], alpha.Children.Select(f => f.Name));
        Assert.Empty(alpha.Children[0].Children);
        var level1 = alpha.Children[1];
        Assert.Equal("Level 2", Assert.Single(level1.Children).Name);
        Assert.Equal("Level 3", Assert.Single(level1.Children[0].Children).Name);
        var beta = result.Folders[1];
        Assert.Equal(["Dev / Ops", "Empty beta"], beta.Children.Select(f => f.Name));
        Assert.Empty(beta.Children[1].Children);
    }

    [Fact]
    public void ChromiumJson_ImportsEmptyFoldersAndDeepHierarchyInOrder()
    {
        const string json = """
            {
              "roots": {
                "bookmark_bar": {
                  "type": "folder", "name": "Bookmarks bar",
                  "children": [
                    { "type": "folder", "name": "Empty A", "children": [] },
                    { "type": "url", "name": "First", "url": "https://example.com/1" },
                    { "type": "folder", "name": "Deep", "children": [
                        { "type": "folder", "name": "Deeper", "children": [
                            { "type": "url", "name": "Nested", "url": "https://example.com/2" }
                        ] }
                    ] }
                  ]
                },
                "other": { "type": "folder", "name": "Other bookmarks", "children": [] }
              }
            }
            """;

        var result = BookmarkParser.Parse(json, "Bookmarks.json");

        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(["Bookmarks bar"], result.Entries[0].FolderSegments);
        Assert.Equal(0, result.Entries[0].SortOrder);
        Assert.Equal(["Bookmarks bar", "Deep", "Deeper"], result.Entries[1].FolderSegments);
        Assert.Equal(1, result.Entries[1].SortOrder);

        Assert.Equal(["Bookmarks bar", "Other bookmarks"], result.Folders.Select(f => f.Name));
        var bar = result.Folders[0];
        Assert.Equal(["Empty A", "Deep"], bar.Children.Select(f => f.Name));
        Assert.Empty(bar.Children[0].Children);
        Assert.Equal("Deeper", Assert.Single(bar.Children[1].Children).Name);
        Assert.Empty(result.Folders[1].Children);
    }

    [Fact]
    public void FirefoxJson_ImportsEmptyContainersAndDeepHierarchy()
    {
        const string json = """
            {
              "guid": "root________", "title": "", "type": "text/x-moz-place-container",
              "children": [
                { "guid": "menu________", "title": "Bookmarks Menu", "type": "text/x-moz-place-container",
                  "children": [
                    { "title": "Empty", "type": "text/x-moz-place-container", "children": [] },
                    { "title": "Deep", "type": "text/x-moz-place-container",
                      "children": [
                        { "title": "Deeper", "type": "text/x-moz-place-container",
                          "children": [
                            { "title": "Post", "type": "text/x-moz-place", "uri": "https://example.org/post" }
                          ]
                        }
                      ]
                    }
                  ]
                },
                { "title": "Toolbar", "type": "text/x-moz-place-container", "children": [] }
              ]
            }
            """;

        var result = BookmarkParser.Parse(json, "bookmarks-2026.json");

        var entry = Assert.Single(result.Entries);
        Assert.Equal(["Bookmarks Menu", "Deep", "Deeper"], entry.FolderSegments);
        Assert.Equal("Bookmarks Menu / Deep / Deeper", entry.FolderPath);
        Assert.Equal(0, entry.SortOrder);

        Assert.Equal(["Bookmarks Menu", "Toolbar"], result.Folders.Select(f => f.Name));
        var menu = result.Folders[0];
        Assert.Equal(["Empty", "Deep"], menu.Children.Select(f => f.Name));
        Assert.Empty(menu.Children[0].Children);
        Assert.Equal("Deeper", Assert.Single(menu.Children[1].Children).Name);
        Assert.Empty(result.Folders[1].Children);
    }

    [Fact]
    public void Parse_RejectsUnrecognizedOrEmptyInput()
    {
        Assert.Throws<BookmarkFormatException>(() => BookmarkParser.Parse("", "empty.html"));
        Assert.Throws<BookmarkFormatException>(() => BookmarkParser.Parse("just some text", "notes.txt"));
        Assert.Throws<BookmarkFormatException>(() => BookmarkParser.Parse("{\"hello\": 1}", "unknown.json"));
    }

    [Theory]
    [InlineData("samples/chromium-bookmarks.html", "Chromium", "HTML", 14)]
    [InlineData("samples/firefox-bookmarks.html", "Firefox", "HTML", 7)]
    [InlineData("samples/chromium-bookmarks.json", "Chromium", "JSON", 2)]
    public async Task SampleFiles_ParseExpectedCounts(string relativePath, string browser, string format, int expectedCount)
    {
        var path = Path.Combine(RepoPaths.Root, relativePath);
        var result = await BookmarkParser.ParseFileAsync(path);

        Assert.Equal(browser, result.Browser);
        Assert.Equal(format, result.Format);
        Assert.Equal(expectedCount, result.Entries.Count);
        Assert.All(result.Entries, entry =>
        {
            Assert.StartsWith("http", entry.Url, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(entry.Title));
        });
    }
}
