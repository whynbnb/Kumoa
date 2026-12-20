using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>Presentation wrapper around a <see cref="LinkRecord"/> used in the link list and detail panel.</summary>
public sealed record GitHubLanguageChip(string Name, string PercentText, IBrush Color, string TooltipText)
{
    public bool HasPercent => !string.IsNullOrEmpty(PercentText);
}

public sealed partial class LinkItemViewModel : ObservableObject
{
    private static readonly Color[] AvatarColors =
    [
        Color.Parse("#5B7CFA"), Color.Parse("#E08A3C"), Color.Parse("#3BA7C9"), Color.Parse("#C7659A"),
        Color.Parse("#8B6FE0"), Color.Parse("#D4A03C"), Color.Parse("#D46B5E"), Color.Parse("#4E8FB8"),
    ];

    private static readonly Color[] LanguageFallbackColors =
    [
        Color.Parse("#5B7CFA"), Color.Parse("#E08A3C"), Color.Parse("#3BA7C9"), Color.Parse("#C7659A"),
        Color.Parse("#8B6FE0"), Color.Parse("#D4A03C"), Color.Parse("#D46B5E"), Color.Parse("#4E8FB8"),
    ];

    private static readonly IReadOnlyDictionary<string, Color> LanguageColors =
        new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            ["Assembly"] = Color.Parse("#A67C52"), ["Batchfile"] = Color.Parse("#8FA31E"),
            ["C"] = Color.Parse("#7D8590"), ["C#"] = Color.Parse("#3B9A5C"), ["C++"] = Color.Parse("#F34B7D"),
            ["CMake"] = Color.Parse("#D15A4A"), ["CSS"] = Color.Parse("#8B6FE0"), ["Clojure"] = Color.Parse("#DB5855"),
            ["Dart"] = Color.Parse("#2BB8C4"), ["Dockerfile"] = Color.Parse("#4E8FB8"), ["Elixir"] = Color.Parse("#9B6BB8"),
            ["Erlang"] = Color.Parse("#C1579E"), ["F#"] = Color.Parse("#7C67C9"), ["Go"] = Color.Parse("#2AA9D6"),
            ["Haskell"] = Color.Parse("#7A66B8"), ["HTML"] = Color.Parse("#E8623A"), ["Java"] = Color.Parse("#C98A2E"),
            ["JavaScript"] = Color.Parse("#E5C542"), ["Jupyter Notebook"] = Color.Parse("#DA5B0B"),
            ["Kotlin"] = Color.Parse("#A97BFF"), ["Lua"] = Color.Parse("#3E6BE0"), ["Makefile"] = Color.Parse("#6B8E23"),
            ["Markdown"] = Color.Parse("#5B8DEF"), ["Nim"] = Color.Parse("#E0B33A"), ["Objective-C"] = Color.Parse("#4F8BE8"),
            ["OCaml"] = Color.Parse("#E08A3C"), ["Perl"] = Color.Parse("#3BA7C9"), ["PHP"] = Color.Parse("#7B86C9"),
            ["PowerShell"] = Color.Parse("#4A6FA5"), ["Python"] = Color.Parse("#4B8BBE"), ["R"] = Color.Parse("#4F86C6"),
            ["Racket"] = Color.Parse("#9F5AA8"), ["Ruby"] = Color.Parse("#D9534F"), ["Rust"] = Color.Parse("#D9A080"),
            ["Scala"] = Color.Parse("#C22D40"), ["Shell"] = Color.Parse("#6FBF6A"), ["Svelte"] = Color.Parse("#FF5A2E"),
            ["Swift"] = Color.Parse("#F06A45"), ["TypeScript"] = Color.Parse("#4A8FE2"), ["Vue"] = Color.Parse("#4FC08D"),
            ["Zig"] = Color.Parse("#EC915C"),
        };

    private readonly LocalizationService _loc;
    private readonly Action<LinkItemViewModel> _checkedChanged;
    private readonly Func<LinkItemViewModel, Task> _toggleFavorite;

    public LinkItemViewModel(
        LinkRecord model,
        LocalizationService loc,
        Action<LinkItemViewModel> checkedChanged,
        Func<LinkItemViewModel, Task> toggleFavorite)
    {
        Model = model;
        _loc = loc;
        _checkedChanged = checkedChanged;
        _toggleFavorite = toggleFavorite;
        ApplyAvatar(model);
    }

    public LinkRecord Model { get; private set; }
    public string Id => Model.Id;

    /// <summary>Refreshes this row in place when its underlying record changed, avoiding list rebuild jumps.</summary>
    public bool UpdateModel(LinkRecord model)
    {
        if (ReferenceEquals(Model, model))
            return false;
        var changed = !Model.ContentEquals(model);
        Model = model;
        if (!changed)
            return false;
        ApplyAvatar(model);
        OnPropertyChanged(string.Empty);
        return true;
    }

    private void ApplyAvatar(LinkRecord model)
    {
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(string.IsNullOrEmpty(model.Domain) ? model.Id : model.Domain);
        var color = AvatarColors[(hash & 0x7FFFFFFF) % AvatarColors.Length];
        AvatarForeground = new SolidColorBrush(color);
        AvatarBackground = new SolidColorBrush(Color.FromArgb(42, color.R, color.G, color.B));

        var glyphSource = model.HasGitHubRepo ? model.GitHubOwner : model.Domain;
        if (string.IsNullOrWhiteSpace(glyphSource))
            glyphSource = model.DisplayTitle;
        var trimmed = glyphSource.Trim();
        AvatarGlyph = trimmed.Length > 0 ? trimmed[..1].ToUpperInvariant() : "•";
        OnPropertyChanged(nameof(AvatarBackground));
        OnPropertyChanged(nameof(AvatarForeground));
        OnPropertyChanged(nameof(AvatarGlyph));
    }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    partial void OnIsCheckedChanged(bool value) => _checkedChanged(this);

    [RelayCommand]
    private Task ToggleFavoriteAsync() => _toggleFavorite(this);

    public IBrush AvatarBackground { get; private set; } = null!;
    public IBrush AvatarForeground { get; private set; } = null!;
    public string AvatarGlyph { get; private set; } = string.Empty;

    public string Title => Model.DisplayTitle;
    public string Url => Model.Url;
    public string DisplayUrl => UrlNormalizer.GetDisplayUrl(Model.Url, 92);
    public string Domain => Model.Domain;

    public bool IsGitHub => Model.IsGitHub;
    public bool HasGitHubRepo => Model.HasGitHubRepo;
    public bool HasGitHubStars => Model.IsGitHub && Model.GitHubStars > 0;
    public string GitHubStarsCompact => FormatCompact(Model.GitHubStars);
    public string GitHubOwner => Model.GitHubOwner;
    public string GitHubRepo => Model.GitHubRepo;
    public string GitHubRepoFullName => string.IsNullOrWhiteSpace(Model.GitHubOwner) ? string.Empty : $"{Model.GitHubOwner}/{Model.GitHubRepo}";
    public string GitHubHtmlUrl => string.IsNullOrWhiteSpace(Model.GitHubHtmlUrl)
        ? $"https://github.com/{Model.GitHubOwner}/{Model.GitHubRepo}"
        : Model.GitHubHtmlUrl;
    public bool GitHubSynced => Model.GitHubSyncedAtUtc is not null;
    public bool GitHubNotSynced => !GitHubSynced;
    public string GitHubSyncedText => Model.GitHubSyncedAtUtc is { } synced
        ? _loc.Format("DetailSyncedAt", synced.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
        : string.Empty;
    public bool HasGitHubDescription => !string.IsNullOrWhiteSpace(Model.GitHubDescription);
    public string GitHubDescriptionText => HasGitHubDescription ? Model.GitHubDescription : _loc.Get("DetailGitHubDescriptionEmpty");
    private IReadOnlyList<GitHubLanguageShare> GetLanguageShares()
    {
        var list = Model.GitHubLanguages
            .Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Bytes > 0)
            .OrderByDescending(l => l.Bytes)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (list.Count == 0 && !string.IsNullOrWhiteSpace(Model.GitHubLanguage))
            list.Add(new GitHubLanguageShare(Model.GitHubLanguage.Trim(), 0));
        return list;
    }

    private IReadOnlyList<GitHubLanguageChip> BuildLanguageChips(int max)
    {
        var shares = GetLanguageShares();
        var total = shares.Sum(l => l.Bytes);
        var chips = new List<GitHubLanguageChip>();
        foreach (var share in shares.Take(max))
        {
            var percentText = string.Empty;
            if (total > 0 && share.Bytes > 0)
            {
                var percent = share.Bytes * 100d / total;
                percentText = percent < 0.1
                    ? "<0.1%"
                    : percent.ToString("0.#", CultureInfo.InvariantCulture) + "%";
            }
            var tooltip = percentText.Length > 0 ? $"{share.Name} · {percentText}" : share.Name;
            chips.Add(new GitHubLanguageChip(share.Name, percentText, GetLanguageBrush(share.Name), tooltip));
        }
        return chips;
    }

    private static IBrush GetLanguageBrush(string name)
    {
        if (LanguageColors.TryGetValue(name.Trim(), out var color))
            return new SolidColorBrush(color);
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(name.Trim());
        return new SolidColorBrush(LanguageFallbackColors[(hash & 0x7FFFFFFF) % LanguageFallbackColors.Length]);
    }

    public bool HasGitHubLanguage => GetLanguageShares().Count > 0;
    public bool HasGitHubLicense => !string.IsNullOrWhiteSpace(Model.GitHubLicense);
    public string GitHubLanguageText => Model.GitHubLanguage;
    public string GitHubLanguageDisplay
    {
        get
        {
            var primary = GetLanguageShares().FirstOrDefault()?.Name;
            return string.IsNullOrWhiteSpace(primary) ? "—" : primary;
        }
    }
    public IReadOnlyList<GitHubLanguageChip> GitHubLanguageChips => BuildLanguageChips(6);
    public bool HasGitHubLanguageChips => GetLanguageShares().Count > 0;
    public int HiddenLanguageCount => Math.Max(0, GetLanguageShares().Count - 6);
    public bool HasHiddenLanguages => HiddenLanguageCount > 0;
    public string MoreLanguagesText => _loc.Format("MoreLanguagesFormat", HiddenLanguageCount);
    public string GitHubLanguagesSummary
    {
        get
        {
            var chips = BuildLanguageChips(1);
            return string.Join(" · ", chips.Select(c => c.HasPercent ? $"{c.Name} {c.PercentText}" : c.Name));
        }
    }
    public string GitHubLanguagesTooltip => string.Join(" · ",
        GitHubLanguageChips.Select(c => c.HasPercent ? $"{c.Name} {c.PercentText}" : c.Name));
    public string GitHubLicenseText => Model.GitHubLicense;
    public string CategoryText => Model.Category;
    public bool HasGitHubTopics => Model.GitHubTopics.Count > 0;
    public IReadOnlyList<string> GitHubTopics => Model.GitHubTopics.Take(8).ToList();
    public string GitHubTopicsText => string.Join("  ·  ", Model.GitHubTopics.Take(8));
    public string GitHubStarsText => Model.GitHubStars.ToString("N0", CultureInfo.CurrentCulture);
    public string GitHubForksText => Model.GitHubForks.ToString("N0", CultureInfo.CurrentCulture);
    public bool IsGitHubArchived => Model.GitHubArchived;
    public bool IsGitHubNotArchived => !Model.GitHubArchived;

    public bool HasGitHubRelease =>
        !string.IsNullOrWhiteSpace(Model.GitHubLatestReleaseTag) ||
        !string.IsNullOrWhiteSpace(Model.GitHubLatestTag);
    public string GitHubReleaseLabel => !string.IsNullOrWhiteSpace(Model.GitHubLatestReleaseTag)
        ? _loc.Get("GitHubLatestRelease")
        : !string.IsNullOrWhiteSpace(Model.GitHubLatestTag)
            ? _loc.Get("GitHubLatestTag")
            : _loc.Get("GitHubLatestVersion");
    public string GitHubReleaseText
    {
        get
        {
            var isRelease = !string.IsNullOrWhiteSpace(Model.GitHubLatestReleaseTag);
            var tag = isRelease ? Model.GitHubLatestReleaseTag : Model.GitHubLatestTag;
            if (string.IsNullOrWhiteSpace(tag))
                return _loc.Get("GitHubNoRelease");
            var at = isRelease ? Model.GitHubLatestReleaseAtUtc : Model.GitHubLatestTagAtUtc;
            return at is { } date
                ? $"{tag} · {date.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
                : tag;
        }
    }

    public bool HasGitHubLatestCommit =>
        Model.GitHubLatestCommitAtUtc is not null ||
        !string.IsNullOrWhiteSpace(Model.GitHubLatestCommitSha);
    public string GitHubLatestCommitText
    {
        get
        {
            if (!HasGitHubLatestCommit)
                return _loc.Get("GitHubNoCommit");
            var parts = new List<string>();
            if (Model.GitHubLatestCommitAtUtc is { } date)
                parts.Add(date.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(Model.GitHubLatestCommitSha))
                parts.Add(Model.GitHubLatestCommitSha.Length > 7 ? Model.GitHubLatestCommitSha[..7] : Model.GitHubLatestCommitSha);
            return string.Join(" · ", parts);
        }
    }

    public bool IsFavorite => Model.IsFavorite;
    public bool IsNotFavorite => !Model.IsFavorite;
    public string FavoriteMenuText => _loc.Get(IsFavorite ? "LinkMenuUnfavorite" : "LinkMenuFavorite");

    public bool IsBroken => Model.LinkHealth == LinkHealthStatus.Broken;
    public bool IsDmca => Model.GitHubDmca;
    public bool ShowAiStatus => !IsDmca;

    public string LinkHealthStatusLine
    {
        get
        {
            var status = Model.LinkHealth switch
            {
                LinkHealthStatus.Ok => _loc.Get("LinkHealthOk"),
                LinkHealthStatus.Broken => _loc.Get("LinkHealthBroken"),
                LinkHealthStatus.Restricted => _loc.Get("LinkHealthRestricted"),
                _ => _loc.Get("LinkHealthUnknown"),
            };
            if (Model.LinkHealth == LinkHealthStatus.Unknown)
                return status;

            var parts = new List<string>();
            if (Model.LinkHealthHttpStatus > 0)
                parts.Add(_loc.Format("LinkHealthHttpFormat", Model.LinkHealthHttpStatus));
            var error = Model.LinkHealthError;
            if (!string.IsNullOrWhiteSpace(error) && !error.StartsWith("HTTP ", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(error switch
                {
                    "timeout" => _loc.Get("LinkHealthErrorTimeout"),
                    "invalid-url" => _loc.Get("LinkHealthErrorInvalidUrl"),
                    _ => _loc.Format("LinkHealthErrorNetworkFormat", error),
                });
            }
            if (Model.LinkHealthCheckedAtUtc is { } checkedAt)
            {
                parts.Add(_loc.Format("LinkHealthCheckedAtFormat", checkedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
            }
            return parts.Count == 0 ? status : status + " · " + string.Join(" · ", parts);
        }
    }

    public bool IsArchived => Model.IsArchived;
    public bool IsNotArchived => !Model.IsArchived;
    public string ArchiveActionText => _loc.Get(IsArchived ? "DetailUnarchive" : "DetailArchive");

    public ObservableCollection<AnalysisHistoryItemViewModel> AnalysisHistory { get; } = [];
    public ObservableCollection<PageSnapshotItemViewModel> PageSnapshots { get; } = [];
    public bool HasAnalysisHistory => AnalysisHistory.Count > 0;
    public bool HasNoAnalysisHistory => AnalysisHistory.Count == 0;
    public bool HasPageSnapshots => PageSnapshots.Count > 0;
    public bool HasNoPageSnapshots => PageSnapshots.Count == 0;

    /// <summary>Populates the history sections shown in the detail panel.</summary>
    public void SetHistory(
        IReadOnlyList<AnalysisHistoryRecord> analysis,
        IReadOnlyList<PageSnapshotRecord> pages,
        Func<long, Task> applyAnalysis,
        Action<PageSnapshotRecord>? readPage = null)
    {
        AnalysisHistory.Clear();
        foreach (var record in analysis)
            AnalysisHistory.Add(new AnalysisHistoryItemViewModel(record, _loc, applyAnalysis));
        PageSnapshots.Clear();
        foreach (var record in pages)
            PageSnapshots.Add(new PageSnapshotItemViewModel(record, _loc, readPage));
        OnPropertyChanged(nameof(HasAnalysisHistory));
        OnPropertyChanged(nameof(HasNoAnalysisHistory));
        OnPropertyChanged(nameof(HasPageSnapshots));
        OnPropertyChanged(nameof(HasNoPageSnapshots));
    }

    public bool IsNew => Model.AnalysisStatus == AnalysisStatus.New;
    public bool IsAnalyzing => Model.AnalysisStatus == AnalysisStatus.Analyzing;
    public bool IsDone => Model.AnalysisStatus == AnalysisStatus.Done;
    public bool IsFailed => Model.AnalysisStatus == AnalysisStatus.Failed;
    public bool ShowStatusPill => !IsDmca && (IsAnalyzing || IsFailed);

    public string StatusText => Model.AnalysisStatus switch
    {
        AnalysisStatus.Done => _loc.Get("Analyzed"),
        AnalysisStatus.Analyzing => _loc.Get("Analyzing"),
        AnalysisStatus.Failed => _loc.Get("AnalysisFailedLabel"),
        AnalysisStatus.Skipped => _loc.Get("AnalysisSkipped"),
        _ => _loc.Get("NotAnalyzed"),
    };

    public bool HasSummary => !string.IsNullOrWhiteSpace(Model.Summary);
    public bool HasNoSummary => !HasSummary;
    public string SummaryText => HasSummary ? Model.Summary : _loc.Get("EmptySummary");
    public bool SummaryIsPlaceholder => !HasSummary && string.IsNullOrWhiteSpace(Model.Description);

    /// <summary>GitHub cards already show owner/repo and description in the title, so the URL line is redundant.</summary>
    public bool ShowListUrl => !IsGitHub;

    /// <summary>Inline subtitle on the title row, based on link metadata (never the AI summary).</summary>
    public string ListSubtitleText
    {
        get
        {
            if (IsGitHub)
                return Model.GitHubDescription.Trim();
            if (!string.IsNullOrWhiteSpace(Model.Description))
                return Model.Description;
            return DisplayUrl;
        }
    }
    public bool HasListSubtitle => !string.IsNullOrWhiteSpace(ListSubtitleText);

    /// <summary>The AI summary row is always present so cards keep a stable height; it falls back to a status hint.</summary>
    public bool HasListSummary => true;
    public string ListSummaryText
    {
        get
        {
            if (HasSummary)
                return Model.Summary;
            return Model.AnalysisStatus switch
            {
                AnalysisStatus.Analyzing => _loc.Get("ListSummaryAnalyzing"),
                AnalysisStatus.Failed => _loc.Get("ListSummaryFailed"),
                AnalysisStatus.Skipped => _loc.Get("ListSummarySkipped"),
                AnalysisStatus.Done => _loc.Get("ListSummaryEmpty"),
                _ => _loc.Get("ListSummaryPending"),
            };
        }
    }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Model.Description);
    public string DescriptionText => HasDescription ? Model.Description : _loc.Get("DetailNoDescription");
    public bool DisplayCategoryInDetail => !string.IsNullOrWhiteSpace(Model.Category) && IsDone;

    public bool HasTags => Model.Tags.Count > 0;
    public bool HasNoTags => !HasTags;
    public IReadOnlyList<string> VisibleTags
    {
        get
        {
            IEnumerable<string> tags = Model.Tags;
            if (IsDmca)
                tags = tags.OrderByDescending(t => string.Equals(t, "DMCA", StringComparison.OrdinalIgnoreCase));
            return tags.Take(3).ToList();
        }
    }
    public int HiddenTagCount => Math.Max(0, Model.Tags.Count - 3);
    public bool HasHiddenTags => HiddenTagCount > 0;
    public string MoreTagsText => _loc.Format("MoreTagsFormat", HiddenTagCount);
    public string TagsText => Model.Tags.Count > 0 ? string.Join(" · ", Model.Tags) : _loc.Get("DetailNoTags");

    /// <summary>When a card has no tags yet, fill the reserved tag row with neutral information chips.</summary>
    public bool HasFallbackInfoChips => !HasTags;
    public IReadOnlyList<string> FallbackInfoChips
    {
        get
        {
            if (HasTags)
                return [];
            var chips = new List<string> { StatusText };
            if (!string.IsNullOrWhiteSpace(Model.Category))
                chips.Add(Model.Category);
            var source = SourceText;
            if (!string.IsNullOrWhiteSpace(source))
                chips.Add(source);
            return chips.Take(3).ToList();
        }
    }

    public bool IsFailedWithMessage => IsFailed && !string.IsNullOrWhiteSpace(Model.AnalysisError);
    public string AnalysisErrorText => string.IsNullOrWhiteSpace(Model.AnalysisError) ? _loc.Get("AnalysisFailedLabel") : Model.AnalysisError;

    public bool HasAnalyzedMeta => IsDone && !string.IsNullOrWhiteSpace(Model.AnalysisProviderName);
    public string AnalysisStatusText => StatusText;
    public string AnalysisStatusLine
    {
        get
        {
            if (IsDone)
                return HasAnalyzedMeta ? AnalyzedMetaText : _loc.Get("DetailAnalysisDoneLine");
            if (IsAnalyzing)
                return _loc.Get("DetailAnalysisAnalyzingLine");
            if (IsFailed)
                return _loc.Get("DetailAnalysisFailedLine");
            return _loc.Get("DetailAnalysisNewLine");
        }
    }

    public string AnalyzedMetaText
    {
        get
        {
            var baseText = _loc.Format("DetailAnalyzedBy", Model.AnalysisProviderName, Model.AnalysisModel);
            return Model.AnalyzedAtUtc is { } at
                ? $"{baseText} · {at.ToLocalTime():yyyy-MM-dd HH:mm}"
                : baseText;
        }
    }

    public string AnalyzeButtonText => _loc.Get(IsDone ? "DetailReanalyze" : "DetailAnalyze");

    public string SourceText => Model.SourceBrowser switch
    {
        "" => _loc.Get("SourceUnknown"),
        "Manual" => _loc.Get("SourceManual"),
        "github-stars" => _loc.Get("SourceGitHubStars"),
        "github-repos" => _loc.Get("SourceGitHubRepos"),
        "hellogithub-weekly" => _loc.Get("SourceHelloGitHubWeekly"),
        "ruanyf-weekly" => _loc.Get("SourceRuanYifengWeekly"),
        "eryajf-weekly" => _loc.Get("SourceEryajfWeekly"),
        _ => Model.SourceBrowser,
    };

    public string FolderText => string.IsNullOrWhiteSpace(Model.FolderPath) ? _loc.Get("DetailNoFolder") : Model.FolderPath;
    public bool IsVirtual => Model.IsVirtual;
    public bool IsVirtualOnly => Model.IsVirtualOnly;
    public string VirtualFolderBadgeText => _loc.Get("VirtualFolderBadge");
    public bool HasVirtualFolders => Model.VirtualFolderPaths.Count > 0;
    public string VirtualFoldersText => HasVirtualFolders
        ? string.Join(" · ", Model.VirtualFolderPaths)
        : _loc.Get("DetailNoVirtualFolder");
    public string AddedText => Model.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Most recent meaningful update: GitHub's latest commit for repositories, otherwise the last analysis/import.</summary>
    private DateTimeOffset LastUpdatedAtUtc
    {
        get
        {
            if (Model.HasGitHubRepo)
                return Model.GitHubLatestCommitAtUtc ?? Model.GitHubSyncedAtUtc ?? Model.AnalyzedAtUtc ?? Model.ImportedAtUtc;
            return Model.AnalyzedAtUtc ?? Model.GitHubSyncedAtUtc ?? Model.ImportedAtUtc;
        }
    }

    public string UpdatedAtText => LastUpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string ListUpdatedText => _loc.Format("ListUpdatedAtFormat",
        LastUpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    public bool HasListMeta => true;
    public string ListMetaText
    {
        get
        {
            var pieces = new List<string>();
            var languages = HasGitHubRepo ? GitHubLanguagesSummary : string.Empty;
            if (!string.IsNullOrWhiteSpace(languages))
                pieces.Add(languages);
            pieces.Add(ListUpdatedText);
            if (!string.IsNullOrWhiteSpace(Model.FolderPath))
                pieces.Add(Model.FolderPath);
            else if (Model.VirtualFolderPaths.Count > 0)
                pieces.Add(string.Join(" · ", Model.VirtualFolderPaths.Take(2)));
            return string.Join("  ·  ", pieces);
        }
    }

    /// <summary>Full URL and language breakdown shown when hovering the compact meta line.</summary>
    public string ListMetaTooltip
    {
        get
        {
            var lines = new List<string> { Model.Url };
            if (HasGitHubRepo && !string.IsNullOrWhiteSpace(GitHubLanguagesTooltip))
                lines.Add(GitHubLanguagesTooltip);
            if (HasVirtualFolders)
                lines.Add(string.Join(" · ", Model.VirtualFolderPaths));
            lines.Add(ListMetaText);
            return string.Join("\n", lines);
        }
    }

    private static string FormatCompact(int value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "m",
        >= 10_000 => (value / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        >= 1_000 => (value / 1_000d).ToString("0.0", CultureInfo.InvariantCulture) + "k",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };
}
