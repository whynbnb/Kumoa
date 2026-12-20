using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Services;

/// <summary>
/// Parses the markdown issue files of the supported weekly repositories (HelloGitHub and
/// 科技爱好者周刊) into curated content links. Only links inside list items of content sections are
/// extracted; navigation, sponsor, subscription and repository maintenance links are ignored.
/// </summary>
public static partial class WeeklyRepositoryParser
{
    private const int MaxTitleLength = 512;
    private const int MaxDescriptionLength = 1600;

    private static readonly Regex NumberedItemRegex = new(
        @"^\s*(?<num>\d{1,3})、\s*(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex DotItemRegex = new(
        @"^\s*(?<num>\d{1,3})[.．]\s+(?<rest>.+)$", RegexOptions.Compiled);
    private static readonly Regex BulletItemRegex = new(
        @"^\s{0,3}[-*+]\s+(?<rest>.+)$", RegexOptions.Compiled);
    private static readonly Regex HeadingRegex = new(
        @"^(?<level>#{1,6})\s+(?<text>.+?)\s*#*\s*$", RegexOptions.Compiled);
    private static readonly Regex HelloGitHubFileRegex = new(
        @"^HelloGitHub(?<num>\d+)\.md$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WeeklyIssueFileRegex = new(
        @"^issue-(?<num>\d+)\.md$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ImageMarkdownRegex = new(
        @"!\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex HtmlTagRegex = new(
        @"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex HtmlCommentRegex = new(
        @"<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(
        @"\s+", RegexOptions.Compiled);
    private static readonly Regex LeadingCategoryRegex = new(
        @"^\s*\[[^\]\[]{1,12}\]\s*", RegexOptions.Compiled);
    private static readonly Regex LanguageMarkerRegex = new(
        @"^[（(]\s*(?:中文|英文|中英对照|中字|中文字幕|中文版|英文版)\s*[）)]\s*", RegexOptions.Compiled);
    private static readonly Regex BlockQuoteMarkerRegex = new(
        @"(?m)^\s*>\s?", RegexOptions.Compiled);
    private static readonly Regex EscapedMarkdownRegex = new(
        @"\\([\\`*_{}\[\]()#+\-.!])", RegexOptions.Compiled);
    private static readonly Regex ContributorShareRegex = new(
        @"来自\s*@[A-Za-z0-9_.-]+\s*的分享[，,。.]?", RegexOptions.Compiled);
    private static readonly Regex ContributorSubmissionRegex = new(
        @"[（(]\s*@[A-Za-z0-9_.-]+\s*投稿\s*[）)]", RegexOptions.Compiled);

    private static readonly HashSet<string> SkippedHelloGitHubSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "目录", "赞助", "声明",
    };

    private static readonly HashSet<string> SkippedWeeklySections = new(StringComparer.OrdinalIgnoreCase)
    {
        "封面图", "订阅", "欢迎订阅", "鸣谢", "往年回顾", "历史上的本周", "回顾",
        "招聘信息", "声明", "赞助", "说明",
    };

    private sealed record MarkdownLink(string Label, string Destination);

    private sealed class ItemBlock
    {
        public ItemBlock(string section, string firstLine)
        {
            Section = section;
            FirstLine = firstLine;
        }

        public string Section { get; }
        public string FirstLine { get; }
        public List<string> Lines { get; } = [];
    }

    public static WeeklyRepositoryFormat? FormatForKind(string? kind)
        => LinkSyncKinds.Normalize(kind) switch
        {
            LinkSyncKinds.HelloGitHubWeekly => WeeklyRepositoryFormat.HelloGitHub,
            LinkSyncKinds.RuanYifengWeekly => WeeklyRepositoryFormat.RuanYifeng,
            _ => null,
        };

    public static (string Owner, string Repo) RepositoryFor(string kind)
        => LinkSyncKinds.Normalize(kind) == LinkSyncKinds.RuanYifengWeekly
            ? ("ruanyf", "weekly")
            : ("521xueweihan", "HelloGitHub");

    /// <summary>Checks whether a path inside the repository archive is one of the issue files.</summary>
    public static bool TryGetIssueNumber(string kind, string? path, out int issueNumber)
    {
        issueNumber = 0;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = path.Replace('\\', '/').TrimStart('/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        var fileName = segments[^1];

        if (LinkSyncKinds.Normalize(kind) == LinkSyncKinds.HelloGitHubWeekly)
        {
            // The repository also contains English/Japanese translations under content/en and
            // content/ja; only the Chinese originals should be parsed.
            if (segments.Any(s => s.Equals("en", StringComparison.OrdinalIgnoreCase) ||
                                  s.Equals("ja", StringComparison.OrdinalIgnoreCase)))
                return false;
            var match = HelloGitHubFileRegex.Match(fileName);
            return match.Success &&
                   int.TryParse(match.Groups["num"].Value, out issueNumber) &&
                   issueNumber > 0;
        }

        if (LinkSyncKinds.Normalize(kind) == LinkSyncKinds.RuanYifengWeekly)
        {
            if (segments.Any(s => s.Equals("subjects", StringComparison.OrdinalIgnoreCase)))
                return false;
            var match = WeeklyIssueFileRegex.Match(fileName);
            return match.Success &&
                   int.TryParse(match.Groups["num"].Value, out issueNumber) &&
                   issueNumber > 0;
        }

        return false;
    }

    public static IReadOnlyList<WeeklyParsedLink> ParseIssue(string kind, string markdown, int issueNumber)
    {
        var format = FormatForKind(kind);
        return format is null ? [] : ParseIssue(format.Value, markdown, issueNumber);
    }

    public static IReadOnlyList<WeeklyParsedLink> ParseIssue(
        WeeklyRepositoryFormat format,
        string markdown,
        int issueNumber)
    {
        var text = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];
        var lines = text.Split('\n');

        var issueTitle = ExtractIssueTitle(lines);
        if (issueTitle.Length == 0)
            issueTitle = $"#{issueNumber}";

        var results = new List<WeeklyParsedLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var section = string.Empty;
        var inFence = false;
        char fenceChar = '\0';
        ItemBlock? current = null;

        void Flush()
        {
            if (current is null)
                return;
            ParseBlock(format, current, issueTitle, issueNumber, results, seen);
            current = null;
        }

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var marker = trimmed[0];
                if (!inFence)
                {
                    inFence = true;
                    fenceChar = marker;
                }
                else if (marker == fenceChar)
                {
                    inFence = false;
                }
                continue;
            }
            if (inFence)
                continue;

            var heading = HeadingRegex.Match(rawLine);
            if (heading.Success)
            {
                Flush();
                var level = heading.Groups["level"].Value.Length;
                var headingText = CleanHeading(heading.Groups["text"].Value);
                if (level == 1)
                    section = string.Empty;
                else if (level >= 2)
                    section = headingText;
                continue;
            }

            if (IsSkippedSection(format, section))
            {
                Flush();
                continue;
            }

            var itemRest = TryGetItemStart(format, rawLine);
            if (itemRest is not null)
            {
                Flush();
                current = new ItemBlock(section, itemRest);
                continue;
            }

            current?.Lines.Add(rawLine);
        }
        Flush();
        return results;
    }

    private static bool IsSkippedSection(WeeklyRepositoryFormat format, string section)
    {
        if (section.Length == 0)
            return false;
        return format == WeeklyRepositoryFormat.HelloGitHub
            ? SkippedHelloGitHubSections.Contains(section)
            : SkippedWeeklySections.Contains(section);
    }

    private static string? TryGetItemStart(WeeklyRepositoryFormat format, string line)
    {
        var numbered = NumberedItemRegex.Match(line);
        if (numbered.Success)
            return numbered.Groups["rest"].Value;

        var dotted = DotItemRegex.Match(line);
        if (dotted.Success && dotted.Groups["rest"].Value.Contains("](", StringComparison.Ordinal))
            return dotted.Groups["rest"].Value;

        // Both weeklies use numbered entries for recommended items, while ruanyf/weekly also uses
        // ordinary markdown bullet lists in sections such as "一句话新闻".
        if (format == WeeklyRepositoryFormat.RuanYifeng)
        {
            var bullet = BulletItemRegex.Match(line);
            if (bullet.Success)
                return bullet.Groups["rest"].Value;
        }

        return null;
    }

    private static void ParseBlock(
        WeeklyRepositoryFormat format,
        ItemBlock block,
        string issueTitle,
        int issueNumber,
        List<WeeklyParsedLink> results,
        HashSet<string> seen)
    {
        var blockMarkdown = block.FirstLine;
        if (block.Lines.Count > 0)
            blockMarkdown += "\n" + string.Join("\n", block.Lines);
        if (string.IsNullOrWhiteSpace(blockMarkdown))
            return;

        var links = ExtractLinks(blockMarkdown);
        if (links.Count == 0)
            return;

        var cleanedText = CleanBlockText(blockMarkdown);
        var firstTitle = CleanInlineText(links[0].Label);
        var description = BuildDescription(cleanedText, firstTitle);

        foreach (var link in links)
        {
            if (!TryPrepareContentUrl(link.Destination, format, out var url, out var normalized, out var uri) || uri is null)
                continue;
            if (!seen.Add(normalized))
                continue;

            var title = CleanInlineText(link.Label);
            if (title.Length == 0)
                title = UrlNormalizer.GetDomain(url);
            if (title.Length == 0)
                continue;
            title = Truncate(title, MaxTitleLength);

            var hasGitHub = GitHubUrl.TryParseRepo(url, out var owner, out var repo);
            results.Add(new WeeklyParsedLink(
                Url: url,
                NormalizedUrl: normalized,
                Title: title,
                Description: Truncate(description, MaxDescriptionLength),
                IssueTitle: issueTitle,
                IssueNumber: issueNumber,
                Section: block.Section,
                GitHubOwner: hasGitHub ? owner : string.Empty,
                GitHubRepo: hasGitHub ? repo : string.Empty));
        }
    }

    private static string ExtractIssueTitle(string[] lines)
    {
        var inFence = false;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }
            if (inFence)
                continue;
            var heading = HeadingRegex.Match(line);
            if (heading.Success && heading.Groups["level"].Value.Length == 1)
            {
                var title = CleanInlineText(heading.Groups["text"].Value);
                if (title.Length > 0)
                    return title;
            }
        }
        return string.Empty;
    }

    private static string BuildDescription(string cleanedText, string firstTitle)
    {
        var text = cleanedText;
        if (firstTitle.Length > 0 && text.StartsWith(firstTitle, StringComparison.Ordinal))
        {
            text = text[firstTitle.Length..];
            text = text.TrimStart(' ', '\t', '：', ':', '，', ',', '。', '.', '、', '-', '—', '|');
        }
        text = LanguageMarkerRegex.Replace(text, string.Empty).Trim();
        return text;
    }

    private static List<MarkdownLink> ExtractLinks(string markdown)
    {
        var results = new List<MarkdownLink>();
        var i = 0;
        while (i < markdown.Length)
        {
            var c = markdown[i];
            if (c == '\\' && i + 1 < markdown.Length)
            {
                i += 2;
                continue;
            }

            if (c == '!' && i + 1 < markdown.Length && markdown[i + 1] == '[')
            {
                if (TryParseInlineLink(markdown, i + 1, out _, out _, out var imageEnd))
                    i = imageEnd;
                else
                    i += 2;
                continue;
            }

            if (c == '[' && TryParseInlineLink(markdown, i, out var label, out var destination, out var end))
            {
                if (!IsImageOnlyLabel(label))
                    results.Add(new MarkdownLink(label, destination));
                i = end;
                continue;
            }
            i++;
        }
        return results;
    }

    private static bool TryParseInlineLink(
        string text,
        int start,
        out string label,
        out string destination,
        out int end)
    {
        label = string.Empty;
        destination = string.Empty;
        end = start;
        if (start < 0 || start >= text.Length || text[start] != '[')
            return false;

        var depth = 0;
        var close = -1;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\')
            {
                i++;
                continue;
            }
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                depth--;
                if (depth == 0)
                {
                    close = i;
                    break;
                }
            }
        }
        if (close < 0)
            return false;

        var k = close + 1;
        if (k >= text.Length || text[k] != '(')
            return false;
        k++;
        while (k < text.Length && char.IsWhiteSpace(text[k]))
            k++;
        if (k >= text.Length)
            return false;

        string dest;
        if (text[k] == '<')
        {
            var destStart = k + 1;
            var destEnd = text.IndexOf('>', destStart);
            if (destEnd < 0)
                return false;
            dest = text[destStart..destEnd];
            k = destEnd + 1;
            while (k < text.Length && char.IsWhiteSpace(text[k]))
                k++;
            // Optional link title following the angle-bracketed destination.
            if (k < text.Length && text[k] != ')')
            {
                while (k < text.Length)
                {
                    if (text[k] == '\\')
                    {
                        k += 2;
                        continue;
                    }
                    if (text[k] == ')')
                        break;
                    k++;
                }
            }
        }
        else
        {
            var destStart = k;
            var parenDepth = 0;
            while (k < text.Length)
            {
                var c = text[k];
                if (c == '\\' && k + 1 < text.Length)
                {
                    k += 2;
                    continue;
                }
                if (c == '(')
                {
                    parenDepth++;
                    k++;
                    continue;
                }
                if (c == ')')
                {
                    if (parenDepth == 0)
                        break;
                    parenDepth--;
                    k++;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                    break;
                k++;
            }
            dest = text[destStart..k];
            while (k < text.Length && char.IsWhiteSpace(text[k]))
                k++;
            // Optional quoted title ("..." / '...') before the closing parenthesis.
            if (k < text.Length && text[k] != ')')
            {
                while (k < text.Length)
                {
                    if (text[k] == '\\')
                    {
                        k += 2;
                        continue;
                    }
                    if (text[k] == ')')
                        break;
                    k++;
                }
            }
        }

        if (k >= text.Length || text[k] != ')')
            return false;
        end = k + 1;
        label = text[(start + 1)..close];
        destination = dest.Trim();
        return destination.Length > 0;
    }

    private static bool IsImageOnlyLabel(string label)
    {
        var withoutImages = ImageMarkdownRegex.Replace(label ?? string.Empty, string.Empty);
        withoutImages = withoutImages.Replace("![", string.Empty).Replace("]", string.Empty).Trim();
        return withoutImages.Length == 0;
    }

    private static string CleanHeading(string value)
    {
        var text = CleanInlineText(value);
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text;
    }

    private static string CleanInlineText(string? value)
    {
        var text = WebUtility.HtmlDecode(value ?? string.Empty);
        text = ImageMarkdownRegex.Replace(text, " ");
        text = HtmlTagRegex.Replace(text, " ");
        text = text.Replace("**", string.Empty, StringComparison.Ordinal)
                   .Replace("__", string.Empty, StringComparison.Ordinal)
                   .Replace("`", string.Empty, StringComparison.Ordinal);
        text = WhitespaceRegex.Replace(text, " ").Trim();
        return LeadingCategoryRegex.Replace(text, string.Empty).Trim();
    }

    private static string CleanBlockText(string markdown)
    {
        var text = ReplaceLinksWithText(markdown);
        text = HtmlCommentRegex.Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = ImageMarkdownRegex.Replace(text, " ");
        text = HtmlTagRegex.Replace(text, " ");
        text = BlockQuoteMarkerRegex.Replace(text, string.Empty);
        text = text.Replace("**", string.Empty, StringComparison.Ordinal)
                   .Replace("__", string.Empty, StringComparison.Ordinal)
                   .Replace("`", string.Empty, StringComparison.Ordinal);
        text = ContributorShareRegex.Replace(text, string.Empty);
        text = ContributorSubmissionRegex.Replace(text, string.Empty);
        text = WhitespaceRegex.Replace(text, " ").Trim();
        text = LeadingCategoryRegex.Replace(text, string.Empty).Trim();
        return text;
    }

    private static string ReplaceLinksWithText(string markdown)
    {
        var builder = new StringBuilder(markdown.Length);
        var last = 0;
        var i = 0;
        while (i < markdown.Length)
        {
            var c = markdown[i];
            if (c == '\\' && i + 1 < markdown.Length)
            {
                i += 2;
                continue;
            }
            if (c == '!' && i + 1 < markdown.Length && markdown[i + 1] == '[')
            {
                if (TryParseInlineLink(markdown, i + 1, out _, out _, out var imageEnd))
                {
                    builder.Append(markdown, last, i - last);
                    last = imageEnd;
                    i = imageEnd;
                    continue;
                }
                i += 2;
                continue;
            }
            if (c == '[' && TryParseInlineLink(markdown, i, out var label, out _, out var end))
            {
                builder.Append(markdown, last, i - last);
                builder.Append(label);
                last = end;
                i = end;
                continue;
            }
            i++;
        }
        builder.Append(markdown, last, markdown.Length - last);
        return builder.ToString();
    }

    private static bool TryPrepareContentUrl(
        string rawDestination,
        WeeklyRepositoryFormat format,
        out string url,
        out string normalized,
        out Uri? uri)
    {
        url = string.Empty;
        normalized = string.Empty;
        uri = null;
        var value = WebUtility.HtmlDecode(rawDestination ?? string.Empty).Trim();
        if (value.StartsWith('<') && value.EndsWith('>') && value.Length >= 2)
            value = value[1..^1].Trim();
        value = EscapedMarkdownRegex.Replace(value, "$1").Trim();
        if (value.Length == 0)
            return false;

        // HelloGitHub wraps outgoing project links in a click tracking redirect with a target query.
        if (Uri.TryCreate(value, UriKind.Absolute, out var initial) && IsHelloGitHubHost(initial.Host) &&
            initial.AbsolutePath.Contains("/statistics/click", StringComparison.OrdinalIgnoreCase))
        {
            var target = GetQueryParameter(initial.Query, "target");
            if (!string.IsNullOrWhiteSpace(target))
            {
                var candidate = WebUtility.HtmlDecode(target).Trim();
                if (Uri.TryCreate(candidate, UriKind.Absolute, out _))
                    value = candidate;
            }
        }

        if (!UrlNormalizer.TryNormalize(value, out normalized, out uri) || uri is null)
            return false;
        if (IsMaintenanceUrl(uri, format))
            return false;
        url = uri.ToString();
        return true;
    }

    private static bool IsHelloGitHubHost(string host)
        => host.Equals("hellogithub.com", StringComparison.OrdinalIgnoreCase) ||
           host.Equals("www.hellogithub.com", StringComparison.OrdinalIgnoreCase);

    private static string? GetQueryParameter(string query, string name)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;
        var trimmed = query.TrimStart('?');
        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0)
                continue;
            var key = Uri.UnescapeDataString(part[..separator]);
            if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                continue;
            return Uri.UnescapeDataString(part[(separator + 1)..].Replace('+', ' '));
        }
        return null;
    }

    private static bool IsMaintenanceUrl(Uri uri, WeeklyRepositoryFormat format)
    {
        var host = uri.Host.ToLowerInvariant();
        if (IsHelloGitHubHost(host))
            return true;

        if (host is not ("github.com" or "www.github.com"))
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return true;
        var owner = Uri.UnescapeDataString(segments[0]);
        if (format == WeeklyRepositoryFormat.HelloGitHub)
        {
            if (!owner.Equals("521xueweihan", StringComparison.OrdinalIgnoreCase))
                return false;
            if (segments.Length < 2)
                return true;
            var repo = Uri.UnescapeDataString(segments[1]);
            return repo.Equals("HelloGitHub", StringComparison.OrdinalIgnoreCase);
        }

        if (!owner.Equals("ruanyf", StringComparison.OrdinalIgnoreCase))
            return false;
        if (segments.Length < 2)
            return true;
        var weeklyRepo = Uri.UnescapeDataString(segments[1]);
        return weeklyRepo.Equals("weekly", StringComparison.OrdinalIgnoreCase);
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength].TrimEnd();
}
