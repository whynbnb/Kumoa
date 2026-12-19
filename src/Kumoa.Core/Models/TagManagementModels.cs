namespace Kumoa.Core.Models;

/// <summary>Aggregate view of a tag across active links, used by the tag manager.</summary>
public sealed record TagSummary(string Name, int LinkCount, IReadOnlyList<string> Sources)
{
    public bool HasSources => Sources.Count > 0;
}

/// <summary>Outcome of renaming a tag or merging it into an existing tag.</summary>
public sealed record TagMergeResult(string SourceName, string TargetName, int LinksAffected, bool Merged);
