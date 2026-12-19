using System.Net;
using System.Text;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Exporting;

/// <summary>Exports the library to the Netscape bookmark HTML format understood by browsers.</summary>
public static class BookmarkExporter
{
    public static string ToNetscapeHtml(IReadOnlyList<LinkRecord> links, IReadOnlyList<FolderRecord> folders)
    {
        var folderIds = folders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var childFolders = folders
            .GroupBy(f => string.IsNullOrEmpty(f.ParentId) ? string.Empty : f.ParentId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(f => f.SortOrder)
                    .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                StringComparer.Ordinal);
        var linksByFolder = links
            .GroupBy(l => folderIds.Contains(l.FolderId) ? l.FolderId : string.Empty, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(l => l.SortOrder)
                    .ThenBy(l => l.ImportedAtUtc)
                    .ThenBy(l => l.CreatedAtUtc)
                    .ToList(),
                StringComparer.Ordinal);

        var builder = new StringBuilder();
        builder.AppendLine("<!DOCTYPE NETSCAPE-Bookmark-file-1>");
        builder.AppendLine("<!-- This is an automatically generated file.");
        builder.AppendLine("     It will be read and overwritten.");
        builder.AppendLine("     DO NOT EDIT! -->");
        builder.AppendLine("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">");
        builder.AppendLine("<TITLE>Bookmarks</TITLE>");
        builder.AppendLine("<H1>Bookmarks</H1>");
        builder.AppendLine("<DL><p>");

        void WriteLinks(string folderId, int depth)
        {
            if (!linksByFolder.TryGetValue(folderId, out var folderLinks))
                return;
            foreach (var link in folderLinks)
            {
                var indent = new string(' ', depth * 4);
                var title = WebUtility.HtmlEncode(link.DisplayTitle);
                var href = WebUtility.HtmlEncode(link.Url);
                var added = link.CreatedAtUtc.ToUnixTimeSeconds();
                builder.Append(indent)
                    .Append("<DT><A HREF=\"")
                    .Append(href)
                    .Append("\" ADD_DATE=\"")
                    .Append(added)
                    .Append('"');
                if (link.Tags.Count > 0)
                {
                    var tags = string.Join(',', link.Tags.Select(t => t.Replace(",", " ")));
                    builder.Append(" TAGS=\"").Append(WebUtility.HtmlEncode(tags)).Append('"');
                }
                builder.Append('>').Append(title).AppendLine("</A>");
            }
        }

        void WriteFolder(FolderRecord folder, int depth)
        {
            var indent = new string(' ', depth * 4);
            builder.Append(indent)
                .Append("<DT><H3 ADD_DATE=\"")
                .Append(folder.ImportedAtUtc.ToUnixTimeSeconds())
                .Append("\">")
                .Append(WebUtility.HtmlEncode(folder.Name))
                .AppendLine("</H3>");
            builder.Append(indent).AppendLine("<DL><p>");
            WriteLinks(folder.Id, depth + 1);
            if (childFolders.TryGetValue(folder.Id, out var children))
            {
                foreach (var child in children)
                    WriteFolder(child, depth + 1);
            }
            builder.Append(indent).AppendLine("</DL><p>");
        }

        WriteLinks(string.Empty, 1);
        if (childFolders.TryGetValue(string.Empty, out var roots))
        {
            foreach (var root in roots)
                WriteFolder(root, 1);
        }

        builder.AppendLine("</DL><p>");
        return builder.ToString();
    }
}
