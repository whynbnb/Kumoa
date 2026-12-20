using System.Text;

namespace Kumoa.Core.Utilities;

/// <summary>Rules applied when manually cleaning up stored link URLs.</summary>
[Flags]
public enum LinkCleanupRules
{
    None = 0,
    /// <summary>Removes well-known analytics and share tracking query parameters (utm_*, spm_id_from, fbclid, ...).</summary>
    RemoveTrackingParameters = 1 << 0,
    /// <summary>Also removes broader referral parameters such as ref, from, si, feature and campaign tags.</summary>
    RemoveAggressiveTrackingParameters = 1 << 1,
    /// <summary>Canonicalizes GitHub repository links (tree/blob/issues/... pages) to their repository root.</summary>
    NormalizeGitHubRepositoryUrl = 1 << 2,
    /// <summary>Drops URL fragments (#section).</summary>
    RemoveFragment = 1 << 3,
    /// <summary>Rewrites http:// links to https://.</summary>
    UpgradeToHttps = 1 << 4,
    /// <summary>Removes a leading www. from the host.</summary>
    StripWwwPrefix = 1 << 5,
    /// <summary>Unifies non-customized GitHub repository titles to owner/repo.</summary>
    NormalizeGitHubTitle = 1 << 6,
}

/// <summary>Named rule combinations shown as styles in the cleanup UI.</summary>
public static class LinkCleanupPresets
{
    /// <summary>One-click quick cleanup: strip tracking parameters and collapse GitHub repository subpages.</summary>
    public const LinkCleanupRules Quick =
        LinkCleanupRules.RemoveTrackingParameters |
        LinkCleanupRules.NormalizeGitHubRepositoryUrl |
        LinkCleanupRules.NormalizeGitHubTitle;

    public const LinkCleanupRules Light =
        LinkCleanupRules.RemoveTrackingParameters |
        LinkCleanupRules.NormalizeGitHubRepositoryUrl |
        LinkCleanupRules.NormalizeGitHubTitle;

    public const LinkCleanupRules Standard =
        Light |
        LinkCleanupRules.RemoveFragment;

    public const LinkCleanupRules Aggressive =
        Standard |
        LinkCleanupRules.RemoveAggressiveTrackingParameters |
        LinkCleanupRules.UpgradeToHttps |
        LinkCleanupRules.StripWwwPrefix;
}

/// <summary>Stateless URL cleaner used by the manual link cleanup feature.</summary>
public static class LinkCleaner
{
    private static readonly HashSet<string> BasicTrackingParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "spm", "spm_id_from", "from_spmid", "vd_source", "buvid", "bbuniqueid",
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid", "yclid", "twclid", "ttclid", "li_fat_id",
        "mc_cid", "mc_eid", "mkt_tok", "_hsenc", "_hsmi", "hsctatracking", "vero_id", "vero_conv",
        "igshid", "igsh", "scid", "sc_cid", "_ga", "_gl", "_openstat",
        "ns_campaign", "ns_mchannel", "ns_source", "ns_linkname", "ns_fee",
        "share_source", "share_medium", "share_plat", "share_session_id", "share_tag",
        "share_times", "share_from", "share_id", "share_token", "share_link",
    };

    private static readonly HashSet<string> AggressiveTrackingParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "ref_src", "ref_url", "from", "source", "si", "feature", "share",
        "ved", "ei", "oq", "gs_lcp", "sxsrf", "sca_esv", "sa", "usg", "esrc", "rlz", "aqs",
        "campaign", "campaign_id", "campaignid", "campid", "custom_clickid", "trk", "trkcampaign",
        "sc_channel", "sc_campaign", "sc_medium", "sc_content", "sc_outcome",
        "elqtrackid", "elqtrack", "assettype", "assetid", "ico",
        "fb_action_ids", "fb_action_types", "fb_source", "fb_ref",
        "action_object_map", "action_type_map", "action_ref_map",
    };

    /// <summary>Cleans a URL according to the given rules. Returns false for non-HTTP(S) or invalid URLs.</summary>
    public static bool TryCleanUrl(string? raw, LinkCleanupRules rules, out string cleaned)
    {
        cleaned = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var candidate = raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;
        if (string.IsNullOrWhiteSpace(uri.Host))
            return false;

        if (rules == LinkCleanupRules.None)
        {
            cleaned = candidate;
            return true;
        }

        // GitHub repository subpages (tree/blob/issues/releases/...) are canonicalized to the repo root.
        if (rules.HasFlag(LinkCleanupRules.NormalizeGitHubRepositoryUrl) &&
            GitHubUrl.TryParseRepo(candidate, out var owner, out var repo))
        {
            cleaned = $"https://github.com/{owner}/{repo}";
            return true;
        }

        var scheme = rules.HasFlag(LinkCleanupRules.UpgradeToHttps) ? "https" : uri.Scheme.ToLowerInvariant();
        var host = uri.Host.ToLowerInvariant();
        if (rules.HasFlag(LinkCleanupRules.StripWwwPrefix) && host.StartsWith("www.", StringComparison.Ordinal))
            host = host[4..];

        var builder = new StringBuilder();
        builder.Append(scheme).Append("://");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            builder.Append(uri.UserInfo).Append('@');
        builder.Append(host);
        if (!uri.IsDefaultPort)
            builder.Append(':').Append(uri.Port);

        var path = uri.AbsolutePath;
        if (path == "/")
            path = string.Empty;
        builder.Append(path);

        var removeBasic = rules.HasFlag(LinkCleanupRules.RemoveTrackingParameters) ||
                          rules.HasFlag(LinkCleanupRules.RemoveAggressiveTrackingParameters);
        var removeAggressive = rules.HasFlag(LinkCleanupRules.RemoveAggressiveTrackingParameters);
        if (removeBasic)
        {
            var query = uri.Query.StartsWith('?') ? uri.Query[1..] : uri.Query;
            if (query.Length > 0)
            {
                var kept = new List<string>();
                foreach (var part in query.Split('&'))
                {
                    if (part.Length == 0)
                        continue;
                    var equals = part.IndexOf('=');
                    var rawKey = equals >= 0 ? part[..equals] : part;
                    var key = Uri.UnescapeDataString(rawKey.Replace('+', ' ')).Trim();
                    if (IsTrackingParameter(key, removeAggressive))
                        continue;
                    kept.Add(part);
                }
                if (kept.Count > 0)
                    builder.Append('?').Append(string.Join('&', kept));
            }
        }
        else if (uri.Query.Length > 1)
        {
            builder.Append(uri.Query);
        }

        if (!rules.HasFlag(LinkCleanupRules.RemoveFragment) && uri.Fragment.Length > 1)
            builder.Append(uri.Fragment);

        cleaned = builder.ToString();
        return true;
    }

    /// <summary>
    /// Extracts the author's project description from a browser-style GitHub bookmark title such as
    /// "GitHub – owner/repo: description" or "owner/repo: description". The description becomes
    /// the canonical subtitle when the title is unified to owner/repo.
    /// </summary>
    public static bool TryExtractGitHubDescription(string? title, string owner, string repo, out string description)
    {
        description = string.Empty;
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return false;

        var text = title.Trim();
        foreach (var prefix in new[] { "GitHub - ", "GitHub – ", "GitHub — ", "GitHub | ", "GitHub: " })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..].Trim();
                break;
            }
        }

        var fullName = $"{owner}/{repo}";
        if (!text.StartsWith(fullName, StringComparison.OrdinalIgnoreCase))
            return false;
        text = text[fullName.Length..].TrimStart();
        if (text.StartsWith(':') || text.StartsWith('：'))
            text = text[1..].Trim();
        else if (text.StartsWith("- ", StringComparison.Ordinal) ||
                 text.StartsWith("– ", StringComparison.Ordinal) ||
                 text.StartsWith("— ", StringComparison.Ordinal))
            text = text[2..].Trim();
        else
            return false;

        const string suffix = "· GitHub";
        if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            text = text[..^suffix.Length].TrimEnd();
        if (text.Length == 0)
            return false;

        description = text;
        return true;
    }

    /// <summary>Returns the canonical owner/repo title for a GitHub repository link.</summary>
    public static bool TryGetCanonicalGitHubTitle(string? url, out string title)
    {
        if (GitHubUrl.TryParseRepo(url, out var owner, out var repo))
        {
            title = $"{owner}/{repo}";
            return true;
        }
        title = string.Empty;
        return false;
    }

    public static bool IsTrackingParameter(string key, bool aggressive)
    {
        if (string.IsNullOrEmpty(key))
            return false;
        if (key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase))
            return true;
        if (BasicTrackingParameters.Contains(key))
            return true;
        if (aggressive && AggressiveTrackingParameters.Contains(key))
            return true;
        return false;
    }
}
