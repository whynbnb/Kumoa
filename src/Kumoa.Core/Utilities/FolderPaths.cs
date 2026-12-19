namespace Kumoa.Core.Utilities;

/// <summary>Helpers for converting between folder segment lists, display paths and lookup keys.</summary>
public static class FolderPaths
{
    public const string DisplaySeparator = " / ";
    private const string KeySeparator = "\u001F";

    public static List<string> NormalizeSegments(IEnumerable<string>? segments)
    {
        if (segments is null)
            return [];
        return segments
            .Select(segment => segment.Trim())
            .Where(segment => segment.Length > 0)
            .ToList();
    }

    /// <summary>Splits a user-entered or legacy path such as <c>Dev / Tools</c> into folder names.</summary>
    public static List<string> FromLegacyPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return [];
        return NormalizeSegments(folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    public static string ToDisplay(IReadOnlyList<string> segments)
        => string.Join(DisplaySeparator, segments);

    public static string ToKey(IReadOnlyList<string> segments)
        => string.Join(KeySeparator, segments.Select(segment => segment.Trim().ToLowerInvariant()));
}
