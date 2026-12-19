using System.Text.RegularExpressions;

namespace Kumoa.Core.Utilities;

public static partial class TagNormalizer
{
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    /// <summary>Trims, de-duplicates and constrains tags so they are safe to store and display.</summary>
    public static List<string> Normalize(IEnumerable<string>? tags, int maxTags = 10)
    {
        var result = new List<string>();
        if (tags is null)
            return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var cleaned = raw.Trim().TrimStart('#').Trim();
            cleaned = WhitespaceRegex().Replace(cleaned, "-");
            cleaned = cleaned.Trim('-', ',', ';');
            if (cleaned.Length > 24)
                cleaned = cleaned[..24].TrimEnd('-');
            if (cleaned.Length == 0)
                continue;
            if (!seen.Add(cleaned))
                continue;

            result.Add(cleaned);
            if (result.Count >= maxTags)
                break;
        }

        return result;
    }
}
