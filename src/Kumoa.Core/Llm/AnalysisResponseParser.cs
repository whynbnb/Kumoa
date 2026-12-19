using System.Text.Json;
using System.Text.RegularExpressions;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Llm;

public sealed class AnalysisParseException : Exception
{
    public AnalysisParseException(string message) : base(message) { }
}

/// <summary>Robustly extracts the structured analysis object from an LLM reply.</summary>
public static partial class AnalysisResponseParser
{
    public static AnalysisResult Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new AnalysisParseException("The model returned an empty reply.");

        var text = raw.Trim();
        // Some reasoning models prepend a <think> block; drop it before looking for JSON.
        text = ThinkBlockRegex().Replace(text, string.Empty).Trim();
        text = CodeFenceRegex().Replace(text, "$1").Trim();

        foreach (var candidate in EnumerateJsonCandidates(text))
        {
            if (TryRead(candidate, out var result))
                return result;
        }

        throw new AnalysisParseException("No valid JSON object with a summary was found in the model reply.");
    }

    private static IEnumerable<string> EnumerateJsonCandidates(string text)
    {
        // Fast path: the whole reply (or the outermost object) is JSON.
        var firstBrace = text.IndexOf('{');
        var lastBrace = text.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            yield return text[firstBrace..(lastBrace + 1)];

            // Fallback: the reply may contain more than one object; try balanced top-level objects.
            var depth = 0;
            var inString = false;
            var escaped = false;
            var start = -1;
            for (var i = firstBrace; i <= lastBrace; i++)
            {
                var ch = text[i];
                if (inString)
                {
                    if (escaped)
                        escaped = false;
                    else if (ch == '\\')
                        escaped = true;
                    else if (ch == '"')
                        inString = false;
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                }
                else if (ch == '{')
                {
                    if (depth == 0)
                        start = i;
                    depth++;
                }
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0 && start >= 0)
                        yield return text[start..(i + 1)];
                }
            }
        }
    }

    private static bool TryRead(string json, out AnalysisResult result)
    {
        result = null!;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            var summary = ReadString(root, "summary");
            if (string.IsNullOrWhiteSpace(summary))
                return false;

            summary = Regex.Replace(summary, @"\s+", " ").Trim();
            if (summary.Length > 1200)
                summary = summary[..1200].TrimEnd() + "…";

            var tags = new List<string>();
            if (root.TryGetProperty("tags", out var tagsElement))
            {
                if (tagsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var tag in tagsElement.EnumerateArray())
                    {
                        if (tag.ValueKind == JsonValueKind.String)
                            tags.Add(tag.GetString() ?? string.Empty);
                    }
                }
                else if (tagsElement.ValueKind == JsonValueKind.String)
                {
                    tags.AddRange((tagsElement.GetString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries));
                }
            }

            var category = ReadString(root, "category");
            category = Regex.Replace(category, @"\s+", " ").Trim();
            if (category.Length > 48)
                category = category[..48].TrimEnd();

            result = new AnalysisResult(summary, TagNormalizer.Normalize(tags, 8), category);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"```(?:json)?\s*(.*?)\s*```", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CodeFenceRegex();
}
