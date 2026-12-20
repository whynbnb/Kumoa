using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Services;

/// <summary>
/// Parses the markdown issue files of the supported weekly repositories (HelloGitHub,
/// 科技爱好者周刊 and 学习周刊) into curated content links. Only links inside content sections are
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
    private static readonly Regex EryajfIssueFileRegex = new(
        @"总第\s*(?<num>\d+)\s*期", RegexOptions.Compiled);
    private static readonly Regex EryajfSeparatorRegex = new(
        @"^\s*-{3,}\s*$", RegexOptions.Compiled);
    private static readonly Regex EryajfDescriptionLabelRegex = new(
        @"(?:项目说明|简单说明|说明|简介)\s*[：:]\s*(?<text>.*)$", RegexOptions.Compiled);
    private static readonly Regex EryajfSectionNumberRegex = new(
        @"^\s*\d+\s*[，,、.．]\s*", RegexOptions.Compiled);
    private static readonly Regex WeeklyImageAssetMonthRegex = new(
        @"asset/(?<year>20\d{2})(?<month>0[1-9]|1[0-2])/", RegexOptions.Compiled);
    private static readonly Regex WeeklyImageDateRegex = new(
        @"bg(?<year>20\d{2})(?<month>0[1-9]|1[0-2])(?<day>\d{2})", RegexOptions.Compiled);
    private static readonly Regex FrontMatterDateRegex = new(
        @"(?m)^date:\s*(?<year>20\d{2})-(?<month>\d{1,2})", RegexOptions.Compiled);
    private static readonly Regex FrontMatterTitleRegex = new(
        @"(?m)^title:\s*(?<title>.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex FrontMatterYearRegex = new(
        @"(?m)^\s*-\s*(?<year>20\d{2})年\s*$", RegexOptions.Compiled);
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
            LinkSyncKinds.EryajfWeekly => WeeklyRepositoryFormat.Eryajf,
            _ => null,
        };

    public static (string Owner, string Repo) RepositoryFor(string kind)
        => LinkSyncKinds.Normalize(kind) switch
        {
            LinkSyncKinds.RuanYifengWeekly => ("ruanyf", "weekly"),
            LinkSyncKinds.EryajfWeekly => ("eryajf", "learning-weekly"),
            _ => ("521xueweihan", "HelloGitHub"),
        };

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

        if (LinkSyncKinds.Normalize(kind) == LinkSyncKinds.EryajfWeekly)
        {
            if (!fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                return false;
            var match = EryajfIssueFileRegex.Match(fileName);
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
        if (format == WeeklyRepositoryFormat.Eryajf)
            return ParseEryajfIssue(text, issueNumber);

        var lines = text.Split('\n');

        var issueTitle = ExtractIssueTitle(lines);
        if (issueTitle.Length == 0)
            issueTitle = $"#{issueNumber}";
        var (issueYear, issueMonth) = ResolveIssueDate(format, text, issueNumber);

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
            ParseBlock(format, current, issueTitle, issueNumber, issueYear, issueMonth, results, seen);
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
        if (format == WeeklyRepositoryFormat.HelloGitHub)
            return SkippedHelloGitHubSections.Contains(section);
        if (format == WeeklyRepositoryFormat.RuanYifeng)
            return SkippedWeeklySections.Contains(section);
        var normalized = CleanInlineText(section);
        return normalized.Contains("前言", StringComparison.Ordinal) ||
               normalized is "声明" or "申明";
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
        int? issueYear,
        int? issueMonth,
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
            var title = CleanInlineText(link.Label);
            EmitParsedLink(format, link, title, description, block.Section, issueTitle,
                issueNumber, issueYear, issueMonth, results, seen);
        }
    }

    private static void EmitParsedLink(
        WeeklyRepositoryFormat format,
        MarkdownLink link,
        string title,
        string description,
        string section,
        string issueTitle,
        int issueNumber,
        int? issueYear,
        int? issueMonth,
        List<WeeklyParsedLink> results,
        HashSet<string> seen)
    {
        if (!TryPrepareContentUrl(link.Destination, format, out var url, out var normalized, out var uri) || uri is null)
            return;
        if (!seen.Add(normalized))
            return;

        title = CleanInlineText(title);
        if (title.Length == 0)
            title = UrlNormalizer.GetDomain(url);
        if (title.Length == 0)
            return;
        title = Truncate(title, MaxTitleLength);

        var hasGitHub = GitHubUrl.TryParseRepo(url, out var owner, out var repo);
        results.Add(new WeeklyParsedLink(
            Url: url,
            NormalizedUrl: normalized,
            Title: title,
            Description: Truncate(description, MaxDescriptionLength),
            IssueTitle: issueTitle,
            IssueNumber: issueNumber,
            Section: section,
            GitHubOwner: hasGitHub ? owner : string.Empty,
            GitHubRepo: hasGitHub ? repo : string.Empty,
            IssueYear: issueYear,
            IssueMonth: issueMonth));
    }

    private static (int? Year, int? Month) ResolveIssueDate(
        WeeklyRepositoryFormat format,
        string content,
        int issueNumber)
    {
        if (format == WeeklyRepositoryFormat.HelloGitHub)
        {
            if (issueNumber <= 0)
                return (null, null);
            // HelloGitHub publishes monthly; issue 128 was released in November 2026.
            const int anchorIssue = 128;
            const int anchorMonths = 2026 * 12 + 10;
            var months = anchorMonths - (anchorIssue - issueNumber);
            var year = months / 12;
            var month = months % 12 + 1;
            return year is >= 2000 and <= 2100 ? (year, month) : (null, null);
        }

        if (format == WeeklyRepositoryFormat.RuanYifeng)
            return ExtractRuanYifengIssueDate(content);
        return (null, null);
    }

    private static (int? Year, int? Month) ExtractRuanYifengIssueDate(string content)
    {
        var match = WeeklyImageAssetMonthRegex.Match(content);
        if (!match.Success)
            match = WeeklyImageDateRegex.Match(content);
        if (!match.Success)
            return (null, null);
        return int.TryParse(match.Groups["year"].Value, out var year) &&
               int.TryParse(match.Groups["month"].Value, out var month) &&
               year is >= 2000 and <= 2100 && month is >= 1 and <= 12
            ? (year, month)
            : (null, null);
    }

    private static IReadOnlyList<WeeklyParsedLink> ParseEryajfIssue(string text, int issueNumber)
    {
        var (body, frontMatterTitle, year, month) = ExtractEryajfFrontMatter(text);
        var issueTitle = CleanInlineText(frontMatterTitle);
        var bodyLines = body.Split('\n');
        if (issueTitle.Length == 0)
            issueTitle = ExtractIssueTitle(bodyLines);
        if (issueTitle.Length == 0)
            issueTitle = $"学习周刊-总第{issueNumber}期";

        var results = new List<WeeklyParsedLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(body))
            return results;

        var sections = new List<(string Heading, List<string> Lines)>();
        var currentHeading = string.Empty;
        var currentLines = new List<string>();
        var inFence = false;
        char fenceChar = '\0';
        foreach (var rawLine in bodyLines)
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
            if (heading.Success && heading.Groups["level"].Value.Length is >= 2 and <= 3)
            {
                sections.Add((currentHeading, currentLines));
                currentHeading = CleanHeading(heading.Groups["text"].Value);
                currentLines = [];
                continue;
            }
            currentLines.Add(rawLine);
        }
        sections.Add((currentHeading, currentLines));

        foreach (var (heading, lines) in sections)
        {
            if (IsSkippedSection(WeeklyRepositoryFormat.Eryajf, heading))
                continue;

            if (heading.Contains("项目：", StringComparison.Ordinal) ||
                heading.Contains("项目:", StringComparison.Ordinal))
            {
                ParseEryajfProjectHeadingSection(
                    heading, lines, issueTitle, issueNumber, year, month, results, seen);
            }
            else
            {
                ParseEryajfLegacySection(
                    heading, lines, issueTitle, issueNumber, year, month, results, seen);
            }
        }
        return results;
    }

    private static void ParseEryajfProjectHeadingSection(
        string heading,
        List<string> lines,
        string issueTitle,
        int issueNumber,
        int? issueYear,
        int? issueMonth,
        List<WeeklyParsedLink> results,
        HashSet<string> seen)
    {
        if (lines.Count == 0)
            return;

        var separator = heading.IndexOfAny(['：', ':']);
        var projectName = separator >= 0 ? heading[(separator + 1)..].Trim() : string.Empty;
        var description = ExtractEryajfDescription(lines);
        if (description.Length == 0)
            description = BuildDescription(CleanBlockText(string.Join("\n", lines)), projectName);

        var addressLines = new List<string>();
        foreach (var line in lines)
        {
            var plain = line.Replace("**", string.Empty, StringComparison.Ordinal);
            if (plain.Contains("地址", StringComparison.Ordinal) && plain.Contains("](", StringComparison.Ordinal))
                addressLines.Add(line);
        }
        var sourceText = addressLines.Count > 0 ? string.Join("\n", addressLines) : string.Join("\n", lines);
        var links = ExtractLinks(sourceText);
        foreach (var link in links)
        {
            var label = CleanInlineText(link.Label);
            var title = projectName.Length > 0 &&
                        (label.Length == 0 || label.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                ? projectName
                : label.Length > 0 ? label : projectName;
            EmitParsedLink(WeeklyRepositoryFormat.Eryajf, link, title, description, "项目",
                issueTitle, issueNumber, issueYear, issueMonth, results, seen);
        }
    }

    private static void ParseEryajfLegacySection(
        string heading,
        List<string> lines,
        string issueTitle,
        int issueNumber,
        int? issueYear,
        int? issueMonth,
        List<WeeklyParsedLink> results,
        HashSet<string> seen)
    {
        if (lines.Count == 0)
            return;

        var sectionName = EryajfSectionNumberRegex.Replace(CleanInlineText(heading), string.Empty).Trim();
        if (sectionName.Length == 0)
            sectionName = CleanInlineText(heading);

        var blocks = new List<List<string>>();
        var current = new List<string>();
        foreach (var line in lines)
        {
            if (EryajfSeparatorRegex.IsMatch(line))
            {
                if (current.Count > 0)
                {
                    blocks.Add(current);
                    current = [];
                }
                continue;
            }

            // Some historical issues omit separators between project/blog entries; a new address
            // bullet starts a new block in that case.
            var trimmedLine = line.TrimStart();
            if (trimmedLine.StartsWith("-", StringComparison.Ordinal) &&
                (trimmedLine.Contains("项目地址", StringComparison.Ordinal) ||
                 trimmedLine.Contains("博客地址", StringComparison.Ordinal)) &&
                current.Any(l => l.Contains("](", StringComparison.Ordinal)))
            {
                blocks.Add(current);
                current = [];
            }
            current.Add(line);
        }
        if (current.Count > 0)
            blocks.Add(current);

        foreach (var block in blocks)
        {
            var blockMarkdown = string.Join("\n", block);
            var links = ExtractLinks(blockMarkdown);
            if (links.Count == 0)
                continue;

            var firstTitle = CleanInlineText(links[0].Label);
            var description = ExtractEryajfDescription(block);
            if (description.Length == 0)
            {
                var cleaned = CleanBlockText(blockMarkdown);
                description = BuildDescription(cleaned, firstTitle);
                description = Regex.Replace(description, @"^(?:项目地址|博客地址|相关文章)\s*[：:]\s*", string.Empty).Trim();
            }

            foreach (var link in links)
            {
                var title = CleanInlineText(link.Label);
                if (title.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    title.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (GitHubUrl.TryParseRepo(title, out var owner, out var repo))
                        title = $"{owner}/{repo}";
                }
                EmitParsedLink(WeeklyRepositoryFormat.Eryajf, link, title, description, sectionName,
                    issueTitle, issueNumber, issueYear, issueMonth, results, seen);
            }
        }
    }

    private static string ExtractEryajfDescription(IEnumerable<string> lines)
    {
        foreach (var rawLine in lines)
        {
            var line = rawLine.Replace("**", string.Empty, StringComparison.Ordinal).Trim();
            if (line.Length == 0 || line.StartsWith(":::", StringComparison.Ordinal))
                continue;
            var match = EryajfDescriptionLabelRegex.Match(line);
            if (!match.Success)
                continue;
            var text = CleanBlockText(match.Groups["text"].Value);
            if (text.Length > 0)
                return text;
        }
        return string.Empty;
    }

    private static (string Body, string Title, int? Year, int? Month) ExtractEryajfFrontMatter(string text)
    {
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
            return (text, string.Empty, null, null);

        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0)
            return (text, string.Empty, null, null);

        var frontMatter = text[4..end];
        var body = end + 4 < text.Length ? text[(end + 4)..] : string.Empty;
        var title = string.Empty;
        int? year = null;
        int? month = null;

        var titleMatch = FrontMatterTitleRegex.Match(frontMatter);
        if (titleMatch.Success)
            title = titleMatch.Groups["title"].Value.Trim().Trim('"', '\'');
        var dateMatch = FrontMatterDateRegex.Match(frontMatter);
        if (dateMatch.Success &&
            int.TryParse(dateMatch.Groups["year"].Value, out var parsedYear) &&
            int.TryParse(dateMatch.Groups["month"].Value, out var parsedMonth) &&
            parsedYear is >= 2000 and <= 2100 && parsedMonth is >= 1 and <= 12)
        {
            year = parsedYear;
            month = parsedMonth;
        }
        else
        {
            var yearMatch = FrontMatterYearRegex.Match(frontMatter);
            if (yearMatch.Success && int.TryParse(yearMatch.Groups["year"].Value, out parsedYear))
                year = parsedYear;
        }

        return (body, title, year, month);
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
        var text = cleanedText.TrimStart();
        text = Regex.Replace(text, @"^(?:[-*+]\s+)+", string.Empty);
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

        if (format == WeeklyRepositoryFormat.Eryajf && host == "wiki.eryajf.net")
        {
            var path = uri.AbsolutePath.Trim('/').ToLowerInvariant();
            return path.Length == 0 ||
                   path.StartsWith("learning-weekly", StringComparison.Ordinal) ||
                   path.StartsWith("reward", StringComparison.Ordinal);
        }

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

        if (format == WeeklyRepositoryFormat.RuanYifeng)
        {
            if (!owner.Equals("ruanyf", StringComparison.OrdinalIgnoreCase))
                return false;
            if (segments.Length < 2)
                return true;
            var weeklyRepo = Uri.UnescapeDataString(segments[1]);
            return weeklyRepo.Equals("weekly", StringComparison.OrdinalIgnoreCase);
        }

        if (format == WeeklyRepositoryFormat.Eryajf)
        {
            if (!owner.Equals("eryajf", StringComparison.OrdinalIgnoreCase))
                return false;
            if (segments.Length < 2)
                return true;
            var repo = Uri.UnescapeDataString(segments[1]);
            return repo.Equals("learning-weekly", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength].TrimEnd();
}
