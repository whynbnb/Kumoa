using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Parsing;

public sealed class BookmarkFormatException : Exception
{
    public BookmarkFormatException(string message) : base(message) { }
    public BookmarkFormatException(string message, Exception inner) : base(message, inner) { }
}

public sealed record BookmarkFileResult(string Browser, string Format, int Added, int Skipped, IReadOnlyList<string> Errors);

/// <summary>
/// Parses bookmark exports: Netscape bookmark HTML (Chromium, Firefox, Safari and Pocket),
/// Chromium's Bookmarks JSON, Firefox's JSON backup, generic bookmark JSON arrays/objects
/// and CSV exports (generic/Raindrop/Pocket style with a URL column).
/// </summary>
public static class BookmarkParser
{
    private static readonly Regex HtmlTokenRegex = new(
        @"(?<dl><DL\s*>)|(?<dlend></DL\s*>)|<DT>\s*<H3[^>]*>(?<htitle>.*?)</H3\s*>|<DT>\s*<A\s+(?<aattrs>[^>]*)>(?<atitle>.*?)</A\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled,
        TimeSpan.FromSeconds(3));

    private static readonly Regex AttributeRegex = new(
        @"(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<bare>[^\s>]+))",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(2));

    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    static BookmarkParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static async Task<BookmarkParseResult> ParseFileAsync(string path, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        var content = DecodeText(bytes);
        return Parse(content, Path.GetFileName(path));
    }

    public static BookmarkParseResult Parse(string content, string fileName = "")
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new BookmarkFormatException("The bookmark file is empty.");

        var trimmed = content.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(content);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("roots", out _))
                    return ParseChromiumJson(root, fileName);
                if (root.ValueKind == JsonValueKind.Object && LooksLikeFirefoxBackup(root))
                    return ParseFirefoxJson(root, fileName);
                var generic = TryParseGenericJson(root, fileName);
                if (generic is not null)
                    return generic;
            }
            catch (JsonException ex)
            {
                throw new BookmarkFormatException("The JSON bookmark file could not be parsed.", ex);
            }

            throw new BookmarkFormatException("Unsupported JSON bookmark format.");
        }

        if (trimmed.Contains("<DL", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("<A ", StringComparison.OrdinalIgnoreCase))
        {
            return ParseNetscapeHtml(content, fileName);
        }

        if (LooksLikeCsv(trimmed))
        {
            var csv = TryParseCsv(content, fileName);
            if (csv is not null)
                return csv;
        }

        throw new BookmarkFormatException("Unrecognized bookmark file. Export bookmarks as HTML, JSON or CSV from your browser or bookmark service.");
    }

    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            var prefix = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
            var match = Regex.Match(prefix, @"charset\s*=\s*[""']?\s*(?<cs>[A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                try
                {
                    return Encoding.GetEncoding(match.Groups["cs"].Value).GetString(bytes);
                }
                catch (ArgumentException)
                {
                    // Fall through to the forgiving UTF-8 decoder.
                }
            }

            return Encoding.UTF8.GetString(bytes);
        }
    }

    // ---------------------------------------------------------------------
    // Netscape bookmark HTML (Chrome, Edge, Brave, Chromium, Firefox exports)
    // ---------------------------------------------------------------------

    private static BookmarkParseResult ParseNetscapeHtml(string content, string fileName)
    {
        var lowerName = fileName.ToLowerInvariant();
        var isPocket = lowerName.Contains("pocket") ||
                       content.Contains("Pocket Export", StringComparison.OrdinalIgnoreCase);
        var isSafari = !isPocket && (lowerName.Contains("safari") ||
                                     content.Contains("BookmarksBar</H3>", StringComparison.OrdinalIgnoreCase) ||
                                     content.Contains("BookmarksMenu</H3>", StringComparison.OrdinalIgnoreCase));
        var isFirefox = !isPocket && !isSafari && (
                        content.Contains("LAST_CHARSET", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("ICON_URI", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("PLACES_ROOT", StringComparison.OrdinalIgnoreCase) ||
                        lowerName.Contains("firefox"));
        var browser = isPocket ? "Pocket" : isSafari ? "Safari" : isFirefox ? "Firefox" : "Chromium";
        var format = "HTML";
        var entries = new List<BookmarkEntry>();
        var rootFolders = new List<BookmarkFolder>();
        var rootContext = new FolderContext(null, rootFolders, []);
        var current = rootContext;
        var stack = new Stack<FolderContext>();
        string? pendingFolder = null;

        try
        {
            foreach (Match match in HtmlTokenRegex.Matches(content))
            {
                if (match.Groups["dl"].Success)
                {
                    if (!string.IsNullOrEmpty(pendingFolder))
                    {
                        var folder = new BookmarkFolder
                        {
                            Name = pendingFolder,
                            SortOrder = current.Children.Count,
                        };
                        current.Children.Add(folder);
                        var childSegments = new List<string>(current.Segments) { pendingFolder };
                        stack.Push(current);
                        current = new FolderContext(pendingFolder, folder.Children, childSegments);
                    }
                    else
                    {
                        // Root list (or an unnamed nested list): stay at the current folder level.
                        stack.Push(current);
                    }

                    pendingFolder = null;
                    continue;
                }

                if (match.Groups["dlend"].Success)
                {
                    if (stack.Count > 0)
                        current = stack.Pop();
                    pendingFolder = null;
                    continue;
                }

                if (match.Groups["htitle"].Success)
                {
                    pendingFolder = CleanTitle(match.Groups["htitle"].Value);
                    continue;
                }

                if (!match.Groups["aattrs"].Success)
                    continue;

                pendingFolder = null;
                var attributes = ParseAttributes(match.Groups["aattrs"].Value);
                if (!attributes.TryGetValue("HREF", out var href) || !UrlNormalizer.TryNormalize(href, out _, out var uri) || uri is null)
                    continue;

                var title = CleanTitle(match.Groups["atitle"].Value);
                if (string.IsNullOrWhiteSpace(title))
                    title = UrlNormalizer.GetDomain(uri.ToString());

                var segments = new List<string>(current.Segments);
                entries.Add(new BookmarkEntry
                {
                    Url = uri.ToString(),
                    Title = title,
                    FolderPath = FolderPaths.ToDisplay(segments),
                    FolderSegments = segments,
                    SortOrder = entries.Count,
                    SourceBrowser = browser,
                    SourceFile = fileName,
                    Tags = ParseTagList(attributes.GetValueOrDefault("TAGS")),
                    AddedAtUtc = ParseUnixSeconds(attributes.GetValueOrDefault("ADD_DATE")),
                });
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new BookmarkFormatException("The bookmark file is too complex to parse safely.", ex);
        }

        if (entries.Count == 0 && rootFolders.Count == 0 && !content.Contains("<DL", StringComparison.OrdinalIgnoreCase))
            throw new BookmarkFormatException("No bookmarks were found in the HTML file.");

        return new BookmarkParseResult(entries, browser, format, rootFolders);
    }

    private static Dictionary<string, string> ParseAttributes(string attributes)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributeRegex.Matches(attributes))
        {
            var name = match.Groups["name"].Value;
            var value = match.Groups["dq"].Success
                ? match.Groups["dq"].Value
                : match.Groups["sq"].Success
                    ? match.Groups["sq"].Value
                    : match.Groups["bare"].Value;
            result[name] = WebUtility.HtmlDecode(value);
        }

        return result;
    }

    private static string CleanTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        var withoutTags = TagRegex.Replace(raw, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return WhitespaceRegex.Replace(decoded, " ").Trim();
    }

    private static List<string> ParseTagList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.TrimStart('#').Trim())
            .Where(t => t.Length is > 0 and <= 24)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
    }

    private static DateTimeOffset? ParseUnixSeconds(string? raw)
    {
        if (long.TryParse(raw, out var seconds) && seconds is > 0 and < 4102444800)
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        return null;
    }

    // ---------------------------------------------------------------------
    // Chromium "Bookmarks" JSON
    // ---------------------------------------------------------------------

    private static BookmarkParseResult ParseChromiumJson(JsonElement root, string fileName)
    {
        var entries = new List<BookmarkEntry>();
        var folders = new List<BookmarkFolder>();
        if (root.TryGetProperty("roots", out var roots) && roots.ValueKind == JsonValueKind.Object)
        {
            foreach (var rootProperty in roots.EnumerateObject())
            {
                if (rootProperty.Value.ValueKind != JsonValueKind.Object)
                    continue;
                WalkChromiumNode(rootProperty.Value, folders, [], entries, fileName);
            }
        }

        return new BookmarkParseResult(entries, "Chromium", "JSON", folders);
    }

    private static void WalkChromiumNode(
        JsonElement node,
        List<BookmarkFolder> parentFolders,
        List<string> parents,
        List<BookmarkEntry> entries,
        string fileName)
    {
        var name = CleanTitle(node.TryGetProperty("name", out var nameProperty) && nameProperty.ValueKind == JsonValueKind.String
            ? nameProperty.GetString() ?? string.Empty
            : string.Empty);
        var type = node.TryGetProperty("type", out var typeProperty) ? typeProperty.GetString() : null;

        if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase))
        {
            var rawUrl = node.TryGetProperty("url", out var urlProperty) ? urlProperty.GetString() : null;
            if (!UrlNormalizer.TryNormalize(rawUrl, out _, out var uri) || uri is null)
                return;

            var segments = new List<string>(parents);
            entries.Add(new BookmarkEntry
            {
                Url = uri.ToString(),
                Title = string.IsNullOrWhiteSpace(name) ? UrlNormalizer.GetDomain(uri.ToString()) : name,
                FolderPath = FolderPaths.ToDisplay(segments),
                FolderSegments = segments,
                SortOrder = entries.Count,
                SourceBrowser = "Chromium",
                SourceFile = fileName,
                AddedAtUtc = ParseChromiumDate(node.TryGetProperty("date_added", out var dateProperty) ? dateProperty.GetString() : null),
            });
            return;
        }

        if (string.Equals(type, "folder", StringComparison.OrdinalIgnoreCase) ||
            node.TryGetProperty("children", out _))
        {
            var childFolders = parentFolders;
            var childParents = parents;
            if (!string.IsNullOrWhiteSpace(name))
            {
                var folder = new BookmarkFolder
                {
                    Name = name,
                    SortOrder = parentFolders.Count,
                };
                parentFolders.Add(folder);
                childFolders = folder.Children;
                childParents = new List<string>(parents) { name };
            }

            if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                    WalkChromiumNode(child, childFolders, childParents, entries, fileName);
            }
        }
    }

    private static DateTimeOffset? ParseChromiumDate(string? raw)
    {
        const long epochDeltaMicroseconds = 11644473600000000L;
        if (!long.TryParse(raw, out var microseconds) || microseconds <= epochDeltaMicroseconds)
            return null;
        var unixMicroseconds = microseconds - epochDeltaMicroseconds;
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMicroseconds / 1000);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------------
    // Firefox JSON backup (bookmarks-*.json)
    // ---------------------------------------------------------------------

    private static bool LooksLikeFirefoxBackup(JsonElement root)
    {
        if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
            (type.GetString() ?? string.Empty).Contains("moz-place", StringComparison.Ordinal))
            return true;
        return root.TryGetProperty("guid", out _) && root.TryGetProperty("children", out _);
    }

    private static BookmarkParseResult ParseFirefoxJson(JsonElement root, string fileName)
    {
        var entries = new List<BookmarkEntry>();
        var folders = new List<BookmarkFolder>();
        WalkFirefoxNode(root, folders, [], entries, fileName);
        return new BookmarkParseResult(entries, "Firefox", "JSON", folders);
    }

    private static void WalkFirefoxNode(
        JsonElement node,
        List<BookmarkFolder> parentFolders,
        List<string> parents,
        List<BookmarkEntry> entries,
        string fileName)
    {
        var type = node.TryGetProperty("type", out var typeProperty) && typeProperty.ValueKind == JsonValueKind.String
            ? typeProperty.GetString() ?? string.Empty
            : string.Empty;
        var title = CleanTitle(GetString(node, "title"));
        var isRoot = title.Length == 0 || title.Equals("root________", StringComparison.Ordinal);

        if (type.Contains("moz-place", StringComparison.Ordinal) && !type.Contains("container", StringComparison.Ordinal))
        {
            var rawUrl = GetString(node, "uri");
            if (string.IsNullOrWhiteSpace(rawUrl))
                rawUrl = GetString(node, "url");
            if (!UrlNormalizer.TryNormalize(rawUrl, out _, out var uri) || uri is null)
                return;

            var segments = new List<string>(parents);
            entries.Add(new BookmarkEntry
            {
                Url = uri.ToString(),
                Title = string.IsNullOrWhiteSpace(title) ? UrlNormalizer.GetDomain(uri.ToString()) : title,
                FolderPath = FolderPaths.ToDisplay(segments),
                FolderSegments = segments,
                SortOrder = entries.Count,
                SourceBrowser = "Firefox",
                SourceFile = fileName,
                Tags = ParseTagList(GetString(node, "tags")),
                AddedAtUtc = ParseFirefoxDate(node),
            });
            return;
        }

        var hasChildren = node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array;
        var childFolders = parentFolders;
        var childParents = parents;

        if (!isRoot)
        {
            var isContainer = type.Contains("container", StringComparison.Ordinal);
            if (hasChildren || isContainer)
            {
                if (title.Length > 0)
                {
                    var folder = new BookmarkFolder
                    {
                        Name = title,
                        SortOrder = parentFolders.Count,
                    };
                    parentFolders.Add(folder);
                    childFolders = folder.Children;
                    childParents = new List<string>(parents) { title };
                }
            }
            else
            {
                return;
            }
        }

        if (hasChildren)
        {
            foreach (var child in children.EnumerateArray())
                WalkFirefoxNode(child, childFolders, childParents, entries, fileName);
        }
    }

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static DateTimeOffset? ParseFirefoxDate(JsonElement node)
    {
        if (!node.TryGetProperty("dateAdded", out var dateProperty))
            return null;
        long microseconds;
        if (dateProperty.ValueKind == JsonValueKind.Number)
            microseconds = dateProperty.GetInt64();
        else if (!long.TryParse(dateProperty.GetString(), out microseconds))
            return null;

        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(microseconds / 1000);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------------
    // Generic bookmark JSON (arrays or objects with a bookmarks/items/links array)
    // ---------------------------------------------------------------------

    private static readonly string[] GenericJsonArrayNames = ["bookmarks", "items", "links"];

    private static bool LooksLikeGenericJsonElement(JsonElement element)
        => element.ValueKind == JsonValueKind.Object &&
           (TryGetFirstString(element, "url", "link", "href", "uri") is not null);

    private static BookmarkParseResult? TryParseGenericJson(JsonElement root, string fileName)
    {
        JsonElement array;
        if (root.ValueKind == JsonValueKind.Array)
        {
            array = root;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            array = default;
            var found = false;
            foreach (var name in GenericJsonArrayNames)
            {
                if (root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Array)
                {
                    array = property;
                    found = true;
                    break;
                }
            }
            if (!found)
                return null;
        }
        else
        {
            return null;
        }

        var candidates = array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList();
        if (candidates.Count == 0 || !candidates.Any(LooksLikeGenericJsonElement))
            return null;

        var entries = new List<BookmarkEntry>();
        foreach (var node in candidates)
        {
            var rawUrl = TryGetFirstString(node, "url", "link", "href", "uri");
            if (!UrlNormalizer.TryNormalize(rawUrl, out _, out var uri) || uri is null)
                continue;

            var title = TryGetFirstString(node, "title", "name", "text") ?? string.Empty;
            var description = TryGetFirstString(node, "description", "note", "notes", "excerpt", "summary") ?? string.Empty;
            var segments = ReadJsonFolder(node);
            var tags = ReadJsonTags(node);
            var addedAt = ReadJsonDate(node);

            entries.Add(new BookmarkEntry
            {
                Url = uri.ToString(),
                Title = string.IsNullOrWhiteSpace(title) ? UrlNormalizer.GetDomain(uri.ToString()) : CleanTitle(title),
                Description = description.Trim(),
                FolderPath = FolderPaths.ToDisplay(segments),
                FolderSegments = segments,
                SortOrder = entries.Count,
                SourceBrowser = "JSON",
                SourceFile = fileName,
                Tags = tags,
                AddedAtUtc = addedAt,
            });
        }

        if (entries.Count == 0)
            return null;

        var browser = root.ValueKind == JsonValueKind.Object
            ? TryGetFirstString(root, "browser", "source") ?? "JSON"
            : "JSON";
        foreach (var entry in entries)
            entry.SourceBrowser = browser;
        return new BookmarkParseResult(entries, browser, "JSON", BuildFolderTree(entries.Select(e => e.FolderSegments)));
    }

    private static string? TryGetFirstString(JsonElement node, params string[] names)
    {
        foreach (var name in names)
        {
            if (!node.TryGetProperty(name, out var property))
                continue;
            if (property.ValueKind == JsonValueKind.String)
            {
                var value = property.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
        }
        return null;
    }

    private static List<string> ReadJsonFolder(JsonElement node)
    {
        if (!node.TryGetProperty("folder", out var folder) || folder.ValueKind == JsonValueKind.Null)
            folder = node.TryGetProperty("folderPath", out var folderPath) ? folderPath
                : node.TryGetProperty("path", out var path) ? path : default;
        if (folder.ValueKind == JsonValueKind.String)
            return SplitFolderPath(folder.GetString());
        if (folder.ValueKind == JsonValueKind.Array)
        {
            return FolderPaths.NormalizeSegments(folder.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString() ?? string.Empty));
        }
        return [];
    }

    private static List<string> ReadJsonTags(JsonElement node)
    {
        if (!node.TryGetProperty("tags", out var tags) || tags.ValueKind == JsonValueKind.Null)
            return [];
        if (tags.ValueKind == JsonValueKind.Array)
        {
            return ParseTagList(string.Join(',', tags.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString())));
        }
        if (tags.ValueKind == JsonValueKind.String)
            return ParseTagList(string.Join(',', SplitTags(tags.GetString())));
        return [];
    }

    private static DateTimeOffset? ReadJsonDate(JsonElement node)
    {
        var names = new[] { "addedAt", "added_at", "createdAt", "created_at", "dateAdded", "date_added", "time_added", "date", "created" };
        foreach (var name in names)
        {
            if (!node.TryGetProperty(name, out var value))
                continue;
            var parsed = ParseFlexibleDate(value);
            if (parsed is not null)
                return parsed;
        }
        return null;
    }

    private static DateTimeOffset? ParseFlexibleDate(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            return FromUnixLikeNumber(number);
        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString();
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            if (long.TryParse(raw.Trim(), out var numeric))
                return FromUnixLikeNumber(numeric);
            if (DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out var parsed))
                return parsed;
        }
        return null;
    }

    private static DateTimeOffset? FromUnixLikeNumber(long value)
    {
        try
        {
            if (value > 100_000_000_000_000) // microseconds
                return DateTimeOffset.FromUnixTimeMilliseconds(value / 1000);
            if (value > 100_000_000_000) // milliseconds
                return DateTimeOffset.FromUnixTimeMilliseconds(value);
            if (value > 0)
                return DateTimeOffset.FromUnixTimeSeconds(value);
        }
        catch (ArgumentOutOfRangeException)
        {
        }
        return null;
    }

    private static List<string> SplitFolderPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        var normalized = raw.Replace('>', '/').Replace('\\', '/');
        return FolderPaths.FromLegacyPath(normalized);
    }

    private static List<string> SplitTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        return raw.Split([',', '，', ';', '；', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    // ---------------------------------------------------------------------
    // CSV exports (Raindrop.io / Pocket / generic spreadsheet exports)
    // ---------------------------------------------------------------------

    private static bool LooksLikeCsv(string trimmed)
    {
        var firstLineEnd = trimmed.IndexOfAny(['\r', '\n']);
        var firstLine = firstLineEnd >= 0 ? trimmed[..firstLineEnd] : trimmed;
        if (!firstLine.Contains(','))
            return false;
        var headers = firstLine.Split(',').Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToList();
        return headers.Any(h => h is "url" or "link" or "href" or "uri" or "website");
    }

    private static BookmarkParseResult? TryParseCsv(string content, string fileName)
    {
        var rows = ParseCsvRows(content);
        if (rows.Count < 2)
            return null;

        var headers = rows[0].Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToList();
        int FindColumn(params string[] names)
        {
            foreach (var name in names)
            {
                var index = headers.IndexOf(name);
                if (index >= 0)
                    return index;
            }
            return -1;
        }

        var urlIndex = FindColumn("url", "link", "href", "uri", "website");
        var titleIndex = FindColumn("title", "name", "text");
        var folderIndex = FindColumn("folder", "folderpath", "folder_path", "path", "collection", "group");
        var tagsIndex = FindColumn("tags", "tag", "labels");
        var descriptionIndex = FindColumn("description", "note", "notes", "excerpt", "summary", "comment");
        var dateIndex = FindColumn("added", "addedat", "added_at", "created", "createdat", "created_at", "date", "dateadded", "time_added");
        if (urlIndex < 0)
            return null;

        var isRaindrop = headers.Contains("excerpt") || headers.Contains("highlights") || headers.Contains("cover");
        var isPocket = !isRaindrop && headers.Contains("time_added") && headers.Contains("status");
        var browser = isRaindrop ? "Raindrop" : isPocket ? "Pocket" : "CSV";

        string Cell(int rowIndex, int columnIndex)
        {
            var row = rows[rowIndex];
            return columnIndex >= 0 && columnIndex < row.Count ? row[columnIndex].Trim() : string.Empty;
        }

        var entries = new List<BookmarkEntry>();
        for (var i = 1; i < rows.Count; i++)
        {
            var rawUrl = Cell(i, urlIndex);
            if (!UrlNormalizer.TryNormalize(rawUrl, out _, out var uri) || uri is null)
                continue;

            var title = Cell(i, titleIndex);
            var segments = SplitFolderPath(Cell(i, folderIndex));
            var description = Cell(i, descriptionIndex);
            var addedAt = DateTimeOffset.TryParse(Cell(i, dateIndex), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var parsedDate)
                ? parsedDate
                : long.TryParse(Cell(i, dateIndex), out var numericDate) ? FromUnixLikeNumber(numericDate) : null;

            entries.Add(new BookmarkEntry
            {
                Url = uri.ToString(),
                Title = string.IsNullOrWhiteSpace(title) ? UrlNormalizer.GetDomain(uri.ToString()) : CleanTitle(title),
                Description = description,
                FolderPath = FolderPaths.ToDisplay(segments),
                FolderSegments = segments,
                SortOrder = entries.Count,
                SourceBrowser = browser,
                SourceFile = fileName,
                Tags = ParseTagList(string.Join(',', SplitTags(Cell(i, tagsIndex)))),
                AddedAtUtc = addedAt,
            });
        }

        if (entries.Count == 0)
            return null;

        return new BookmarkParseResult(entries, browser, "CSV", BuildFolderTree(entries.Select(e => e.FolderSegments)));
    }

    /// <summary>RFC 4180 style CSV row parser with quoted fields and embedded newlines.</summary>
    private static List<List<string>> ParseCsvRows(string content)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
                continue;
            }

            switch (ch)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    if (i + 1 < content.Length && content[i + 1] == '\n')
                        i++;
                    row.Add(field.ToString());
                    field.Clear();
                    AddRow(rows, row);
                    row = [];
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    AddRow(rows, row);
                    row = [];
                    break;
                default:
                    field.Append(ch);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            AddRow(rows, row);
        }
        return rows;
    }

    private static void AddRow(List<List<string>> rows, List<string> row)
    {
        if (row.All(string.IsNullOrWhiteSpace))
            return;
        rows.Add(row);
    }

    private static List<BookmarkFolder> BuildFolderTree(IEnumerable<IReadOnlyList<string>> paths)
    {
        var roots = new List<BookmarkFolder>();
        foreach (var segments in paths)
        {
            var current = roots;
            foreach (var segment in segments)
            {
                var existing = current.FirstOrDefault(f => string.Equals(f.Name, segment, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    existing = new BookmarkFolder { Name = segment, SortOrder = current.Count };
                    current.Add(existing);
                }
                current = existing.Children;
            }
        }
        return roots;
    }

    private sealed class FolderContext
    {
        public FolderContext(string? name, List<BookmarkFolder> children, List<string> segments)
        {
            Name = name;
            Children = children;
            Segments = segments;
        }

        public string? Name { get; }
        public List<BookmarkFolder> Children { get; }
        public List<string> Segments { get; }
    }
}
