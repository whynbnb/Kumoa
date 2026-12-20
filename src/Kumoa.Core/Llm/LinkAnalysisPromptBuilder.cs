using System.Text;
using Kumoa.Core.Models;

namespace Kumoa.Core.Llm;

public static class LinkAnalysisPromptBuilder
{
    public static string BuildInstructions(string languageCode, IReadOnlyList<string>? categories = null, string? customPrompt = null)
    {
        var language = LanguageName(languageCode);
        var fixedCategories = (categories ?? [])
            .Select(c => (c ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();
        var categoryRule = fixedCategories.Count > 0
            ? $"3. category: choose exactly one label from this fixed list and copy it verbatim: {string.Join(" / ", fixedCategories)}. Never invent a new category label."
            : $"3. category: one short category label in {language} (for example \"开发工具\", \"学习资源\", \"设计灵感\" or \"Developer Tools\", \"Learning\", \"Design Inspiration\").";

        var builder = new StringBuilder();
        builder.AppendLine("You are Kumoa's link librarian. You analyse saved web bookmarks and produce concise, useful catalogue entries for a personal knowledge library.");
        builder.AppendLine();
        builder.AppendLine("Return ONLY one valid JSON object. Do not wrap it in Markdown code fences. Do not add explanations before or after the JSON.");
        builder.AppendLine("The object must have exactly these fields:");
        builder.AppendLine("{\"summary\": \"<string>\", \"tags\": [\"<string>\", \"...\"], \"category\": \"<string>\"}");
        builder.AppendLine();
        builder.AppendLine("Rules:");
        builder.AppendLine($"1. summary: 1–2 sentences (at most 55 words / 100 Chinese characters) explaining what the link is and why it is useful. Use only facts present in the supplied data; never invent features, numbers or claims. Write the summary in {language}.");
        builder.AppendLine($"2. tags: 3 to 6 short tags. Lowercase, no leading '#', no punctuation at the start, use hyphens instead of spaces, maximum 24 characters per tag. Prefer concrete topics and technologies. Write tags in {language}, except proper nouns and technical names which stay in their usual form (for example \"github\", \"llm\", \"rust\").");
        builder.AppendLine(categoryRule);
        builder.AppendLine("4. For GitHub repositories, base the summary on the repository description, language, topics and README excerpt when available. Mention what the project does and who it is for.");
        builder.AppendLine("5. If the supplied data is sparse, stay high-level and describe the apparent topic from the URL, site and title rather than guessing specifics.");

        if (!string.IsNullOrWhiteSpace(customPrompt))
        {
            builder.AppendLine();
            builder.AppendLine("Additional instructions from the user (follow them unless they conflict with the JSON output rules above):");
            builder.AppendLine(Clip(customPrompt, 2000));
        }

        return builder.ToString();
    }

    /// <summary>Trims the prompt input to approximately <paramref name="contextLength"/> tokens (3 characters per token).</summary>
    public static string ApplyContextBudget(string input, int? contextLength)
    {
        if (contextLength is not > 0)
            return input;
        var maxChars = Math.Max(256, contextLength.Value * 3);
        if (input.Length <= maxChars)
            return input;
        return input[..maxChars].TrimEnd() + "…";
    }

    public static string BuildInput(LinkRecord link, PageMetadata? page, GitHubRepoInfo? repo, string? readme, string languageCode)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Analyse this saved link and return the JSON object.");
        builder.AppendLine();
        builder.AppendLine($"Output language: {LanguageName(languageCode)}");
        builder.AppendLine($"URL: {link.Url}");
        builder.AppendLine($"Title: {Clip(link.Title, 300)}");
        if (!string.IsNullOrWhiteSpace(link.FolderPath))
            builder.AppendLine($"Bookmark folder: {Clip(link.FolderPath, 240)}");
        if (link.VirtualFolderPaths.Count > 0)
            builder.AppendLine($"Virtual folders: {Clip(string.Join(" | ", link.VirtualFolderPaths), 240)}");
        if (!string.IsNullOrWhiteSpace(link.Description))
            builder.AppendLine($"Existing description / notes: {Clip(link.Description, 700)}");
        if (link.Tags.Count > 0)
            builder.AppendLine($"Existing tags: {string.Join(", ", link.Tags.Take(12))}");

        if (repo is not null)
        {
            builder.AppendLine();
            builder.AppendLine("GitHub repository metadata (from the GitHub API):");
            builder.AppendLine($"- Full name: {repo.FullName}");
            if (!string.IsNullOrWhiteSpace(repo.Description))
                builder.AppendLine($"- Description: {Clip(repo.Description, 600)}");
            if (!string.IsNullOrWhiteSpace(repo.Language))
                builder.AppendLine($"- Primary language: {repo.Language}");
            var languageShares = repo.LanguageShares;
            var languageTotal = languageShares.Sum(l => l.Bytes);
            if (languageShares.Count > 0 && languageTotal > 0)
            {
                var breakdown = string.Join(", ", languageShares.Take(8).Select(l =>
                    $"{l.Name} {(l.Bytes * 100d / languageTotal).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}%"));
                builder.AppendLine($"- Languages: {breakdown}");
            }
            builder.AppendLine($"- Stars: {repo.Stars}; Forks: {repo.Forks}");
            if (repo.Topics.Count > 0)
                builder.AppendLine($"- Topics: {string.Join(", ", repo.Topics.Take(16))}");
            if (!string.IsNullOrWhiteSpace(repo.License))
                builder.AppendLine($"- License: {repo.License}");
            if (!string.IsNullOrWhiteSpace(repo.Homepage))
                builder.AppendLine($"- Homepage: {Clip(repo.Homepage, 200)}");
            if (!string.IsNullOrWhiteSpace(repo.LatestReleaseTag))
                builder.AppendLine($"- Latest release: {repo.LatestReleaseTag}" + (repo.LatestReleaseAtUtc is { } released ? $" ({released:yyyy-MM-dd})" : ""));
            else if (!string.IsNullOrWhiteSpace(repo.LatestTag))
                builder.AppendLine($"- Latest tag: {repo.LatestTag}" + (repo.LatestTagAtUtc is { } tagged ? $" ({tagged:yyyy-MM-dd})" : ""));
            if (repo.LatestCommitAtUtc is { } committed)
                builder.AppendLine($"- Latest commit: {committed:yyyy-MM-dd}" + (string.IsNullOrWhiteSpace(repo.LatestCommitSha) ? "" : $" ({repo.LatestCommitSha[..Math.Min(7, repo.LatestCommitSha.Length)]})"));
            if (repo.Archived)
                builder.AppendLine("- Status: archived by the owner");
            if (!string.IsNullOrWhiteSpace(readme))
            {
                builder.AppendLine();
                builder.AppendLine("README excerpt:");
                builder.AppendLine(Clip(readme, 3600));
            }
        }
        else if (page is not null)
        {
            builder.AppendLine();
            builder.AppendLine("Page metadata (fetched from the public web page):");
            if (!string.IsNullOrWhiteSpace(page.Title))
                builder.AppendLine($"- Page title: {Clip(page.Title, 300)}");
            if (!string.IsNullOrWhiteSpace(page.SiteName))
                builder.AppendLine($"- Site name: {Clip(page.SiteName, 160)}");
            if (!string.IsNullOrWhiteSpace(page.Description))
                builder.AppendLine($"- Meta description: {Clip(page.Description, 700)}");
            if (!string.IsNullOrWhiteSpace(page.Excerpt))
            {
                builder.AppendLine("- Visible text excerpt:");
                builder.AppendLine(Clip(page.Excerpt, 1400));
            }
        }

        return builder.ToString();
    }

    public static string BuildRepairInput(string previousAnswer)
    {
        return $"""
            Your previous reply could not be parsed. Convert it into the required JSON object with the fields "summary", "tags" and "category".
            Return ONLY the JSON object, with no Markdown fences or commentary.

            Previous reply:
            {Clip(previousAnswer, 3000)}
            """;
    }

    private static string LanguageName(string languageCode)
        => languageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "Simplified Chinese (简体中文)"
            : "English";

    private static string Clip(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var singleLine = value.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return singleLine.Length <= max ? singleLine : singleLine[..max] + "…";
    }
}
