using System.Text;
using Kumoa.Core.Models;

namespace Kumoa.Core.Exporting;

/// <summary>Exports arbitrary link selections or filtered views to CSV and Markdown.</summary>
public static class LinkExporter
{
    public static string ToCsv(IReadOnlyList<LinkRecord> links)
    {
        var builder = new StringBuilder();
        builder.Append("Title,Url,Folder,Tags,Category,Summary,Description,Favorite,Archived,Created\r\n");
        foreach (var link in links)
        {
            var fields = new[]
            {
                link.DisplayTitle,
                link.Url,
                link.FolderPath,
                string.Join("; ", link.Tags),
                link.Category,
                link.Summary,
                link.Description,
                link.IsFavorite ? "true" : "false",
                link.IsArchived ? "true" : "false",
                link.CreatedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            };
            builder.Append(string.Join(',', fields.Select(EscapeCsv))).Append("\r\n");
        }
        return builder.ToString();
    }

    public static string ToMarkdown(IReadOnlyList<LinkRecord> links, string title, string unfiledLabel)
    {
        var builder = new StringBuilder();
        builder.Append("# ").Append(title).AppendLine().AppendLine();

        foreach (var group in links
                     .GroupBy(l => string.IsNullOrWhiteSpace(l.FolderPath) ? string.Empty : l.FolderPath.Trim(), StringComparer.CurrentCultureIgnoreCase)
                     .OrderBy(g => g.Key.Length == 0 ? 1 : 0)
                     .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            builder.Append("## ").Append(group.Key.Length == 0 ? unfiledLabel : group.Key).AppendLine().AppendLine();
            foreach (var link in group)
            {
                var linkTitle = EscapeMarkdownText(link.DisplayTitle);
                builder.Append("- [").Append(linkTitle).Append("](<").Append(link.Url).Append(">)");
                var summary = CollapseWhitespace(link.Summary);
                if (summary.Length > 0)
                    builder.Append(" — ").Append(summary);
                builder.AppendLine();
                if (link.Tags.Count > 0)
                    builder.Append("  - ").Append(string.Join(" ", link.Tags.Select(t => $"`{t.Replace("`", string.Empty)}`"))).AppendLine();
            }
            builder.AppendLine();
        }

        return builder.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string CollapseWhitespace(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string EscapeMarkdownText(string value)
        => value.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]").Replace("\r", " ").Replace("\n", " ");

    public static string EscapeCsv(string? value)
    {
        value ??= string.Empty;
        var needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
