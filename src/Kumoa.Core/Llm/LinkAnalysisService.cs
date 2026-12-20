using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Kumoa.Core.Services;
using Kumoa.Core.Storage;
using Kumoa.Core.Utilities;

namespace Kumoa.Core.Llm;

public sealed record AnalysisContext(
    string Language,
    string GitHubToken,
    bool FetchPageMetadata,
    ProxyOptions Proxy,
    string CustomPrompt = "",
    IReadOnlyList<string>? Categories = null,
    bool UseBrowserRender = false)
{
    public bool Chinese => Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
}

public sealed class AnalysisFailedException : Exception
{
    public AnalysisFailedException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Orchestrates bookmark analysis: GitHub enrichment and page metadata first, then a
/// structured summary/tags/category pass through the MAF-powered analyzer.
/// </summary>
public sealed class LinkAnalysisService
{
    private readonly LinkRepository _repository;
    private readonly GitHubService _github;
    private readonly PageMetadataService _pages;
    private readonly ILinkAnalyzer _analyzer;
    private readonly AsyncConcurrencyGate _aiGate = new(3);

    public LinkAnalysisService(
        LinkRepository repository,
        GitHubService github,
        PageMetadataService pages,
        ILinkAnalyzer analyzer)
    {
        _repository = repository;
        _github = github;
        _pages = pages;
        _analyzer = analyzer;
    }

    /// <summary>Sets the maximum number of concurrent LLM requests (clamped to 1–8).</summary>
    public void SetAiConcurrency(int concurrency) => _aiGate.SetLimit(Math.Clamp(concurrency, 1, 8));

    public async Task<AnalysisOutcome> AnalyzeAsync(
        LinkRecord link,
        LlmProviderConfig provider,
        AnalysisContext context,
        CancellationToken ct = default)
    {
        var chinese = context.Chinese;
        var warnings = new List<string>();
        GitHubRepoInfo? repoInfo = null;
        string? readme = null;
        PageMetadata? page = null;

        // A repository already marked as DMCA-blocked is never sent to the LLM.
        if (link.GitHubDmca)
        {
            await _repository.MarkGitHubDmcaAsync(link.Id, ct).ConfigureAwait(false);
            var existing = await _repository.GetLinkAsync(link.Id, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                link.AnalysisStatus = existing.AnalysisStatus;
                link.AnalysisError = existing.AnalysisError;
                link.Tags = existing.Tags;
            }
            else
            {
                link.AnalysisStatus = AnalysisStatus.Skipped;
                link.AnalysisError = string.Empty;
            }
            return new AnalysisOutcome(
                link.Id, link.Summary, link.Category, link.Tags, GitHubSynced: false, Warning: string.Empty, Skipped: true);
        }

        var previousStatus = link.AnalysisStatus;
        if (previousStatus == AnalysisStatus.Analyzing)
            previousStatus = AnalysisStatus.New;
        var previousError = link.AnalysisError;
        link.AnalysisStatus = AnalysisStatus.Analyzing;
        link.AnalysisError = string.Empty;

        try
        {
            await _repository.SetAnalysisStateAsync(link.Id, AnalysisStatus.Analyzing, string.Empty, ct).ConfigureAwait(false);

            var hasGitHubRepo = GitHubUrl.TryParseRepo(link.Url, out var owner, out var repo);
            if (hasGitHubRepo)
            {
                // Repository lookup is mandatory for GitHub links: a missing/deleted repository must not
                // fall through to the LLM, otherwise generic AI metadata would be generated from the URL alone.
                try
                {
                    repoInfo = await _github.GetRepositoryAsync(owner, repo, context.GitHubToken, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (GitHubApiException ex) when (ex.IsDmca)
                {
                    // DMCA-blocked repositories are marked with a DMCA tag and skipped by the LLM entirely.
                    await _repository.MarkGitHubDmcaAsync(link.Id, ct).ConfigureAwait(false);
                    var refreshedDmca = await _repository.GetLinkAsync(link.Id, ct).ConfigureAwait(false);
                    if (refreshedDmca is not null)
                    {
                        link.GitHubDmca = true;
                        link.AnalysisStatus = refreshedDmca.AnalysisStatus;
                        link.AnalysisError = refreshedDmca.AnalysisError;
                        link.Tags = refreshedDmca.Tags;
                    }
                    else
                    {
                        link.GitHubDmca = true;
                        link.AnalysisStatus = AnalysisStatus.Skipped;
                        link.AnalysisError = string.Empty;
                        if (!link.Tags.Any(t => string.Equals(t, "DMCA", StringComparison.OrdinalIgnoreCase)))
                            link.Tags = [.. link.Tags, "DMCA"];
                    }
                    return new AnalysisOutcome(
                        link.Id, link.Summary, link.Category, link.Tags, GitHubSynced: false, Warning: string.Empty, Skipped: true);
                }
                catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or OperationCanceledException or TimeoutException)
                {
                    throw new AnalysisFailedException(GitHubErrors.Describe(ex, chinese), ex);
                }

                // Activity and README are supplementary; failures here never block analysis of a found repository.
                try
                {
                    var activity = await _github.GetLatestActivityAsync(owner, repo, context.GitHubToken, repoInfo.DefaultBranch, ct).ConfigureAwait(false);
                    repoInfo = repoInfo.WithActivity(activity);
                    readme = await _github.GetReadmeExcerptAsync(owner, repo, context.GitHubToken, 3600, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or OperationCanceledException or TimeoutException)
                {
                    warnings.Add(GitHubErrors.Describe(ex, chinese));
                }

                LinkFactory.ApplyGitHubInfo(link, repoInfo);
                await _repository.UpdateGitHubAsync(link.Id, repoInfo, ct: ct).ConfigureAwait(false);
                var refreshed = await _repository.GetLinkAsync(link.Id, ct).ConfigureAwait(false);
                if (refreshed is not null)
                    link.Tags = refreshed.Tags;
            }
            else if (context.FetchPageMetadata &&
                     UrlNormalizer.TryNormalize(link.Url, out _, out var pageUri) && pageUri is not null)
            {
                try
                {
                    page = await _pages.FetchAsync(
                        pageUri,
                        ct,
                        allowBrowserFallback: context.UseBrowserRender).WaitAsync(ct).ConfigureAwait(false);
                    if (page is not null)
                    {
                        // Keep an append-only history of fetched page metadata snapshots.
                        await _repository.AddPageSnapshotAsync(link.Id, link.Url, page, ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(link.Description) && !string.IsNullOrWhiteSpace(page.Description))
                        {
                            link.Description = page.Description;
                            await _repository.UpdateDescriptionIfEmptyAsync(link.Id, page.Description, ct).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
                {
                    // Page metadata is best-effort; continue with the bookmark data alone.
                }
            }

            var result = await RunLlmAsync(link, page, repoInfo, readme, provider, context, ct).ConfigureAwait(false);

            await _repository.UpdateAnalysisSuccessAsync(
                link.Id,
                result.Summary,
                result.Category,
                result.Tags,
                provider.Name,
                provider.Model,
                ct).ConfigureAwait(false);

            return new AnalysisOutcome(
                link.Id,
                result.Summary,
                result.Category,
                result.Tags,
                GitHubSynced: repoInfo is not null,
                Warning: string.Join(" ", warnings));
        }
        catch (OperationCanceledException)
        {
            // Restore the state the link had before this run (usually New or Failed, or Done/previous
            // result when re-analysing) instead of leaving it stuck in Analyzing.
            await SafeSetStateAsync(link.Id, previousStatus, previousError).ConfigureAwait(false);
            link.AnalysisStatus = previousStatus;
            link.AnalysisError = previousError;
            throw;
        }
        catch (AnalysisFailedException ex)
        {
            await PersistFailureAsync(link, ex.Message).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            var message = chinese
                ? $"分析失败：{LlmErrors.Sanitize(ex.Message, provider.ApiKey)}"
                : $"Analysis failed: {LlmErrors.Sanitize(ex.Message, provider.ApiKey)}";
            var wrapped = new AnalysisFailedException(message, ex);
            await PersistFailureAsync(link, message).ConfigureAwait(false);
            throw wrapped;
        }
    }

    /// <summary>
    /// Loads page or GitHub metadata for an unsaved link draft without writing to the database.
    /// GitHub repository lookup failures fail the preview (the LLM is not called for missing repos);
    /// page metadata loading is best-effort and reports what could be loaded.
    /// </summary>
    public async Task<ImportPreviewResult> LoadImportPreviewAsync(
        LinkRecord draft,
        AnalysisContext context,
        CancellationToken ct = default)
    {
        var chinese = context.Chinese;
        var warnings = new List<string>();
        GitHubRepoInfo? repoInfo = null;
        string? readme = null;
        PageMetadata? page = null;

        if (GitHubUrl.TryParseRepo(draft.Url, out var owner, out var repo))
        {
            try
            {
                repoInfo = await _github.GetRepositoryAsync(owner, repo, context.GitHubToken, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GitHubApiException ex) when (ex.IsDmca)
            {
                return new ImportPreviewResult(
                    draft,
                    null,
                    null,
                    string.Empty,
                    GitHubDmca: true,
                    Warning: GitHubErrors.Describe(ex, chinese));
            }
            catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or OperationCanceledException or TimeoutException)
            {
                throw new AnalysisFailedException(GitHubErrors.Describe(ex, chinese), ex);
            }

            try
            {
                var activity = await _github.GetLatestActivityAsync(owner, repo, context.GitHubToken, repoInfo.DefaultBranch, ct).ConfigureAwait(false);
                repoInfo = repoInfo.WithActivity(activity);
                readme = await _github.GetReadmeExcerptAsync(owner, repo, context.GitHubToken, 3600, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or OperationCanceledException or TimeoutException)
            {
                warnings.Add(GitHubErrors.Describe(ex, chinese));
            }

            LinkFactory.ApplyGitHubInfo(draft, repoInfo);
        }
        else if (context.FetchPageMetadata &&
                 UrlNormalizer.TryNormalize(draft.Url, out _, out var pageUri) && pageUri is not null)
        {
            try
            {
                page = await _pages.FetchAsync(
                    pageUri,
                    ct,
                    allowBrowserFallback: context.UseBrowserRender).WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
            {
                // Page metadata is best-effort; the user can still save the bookmark.
            }
        }

        return new ImportPreviewResult(
            draft,
            page,
            repoInfo,
            readme ?? string.Empty,
            GitHubDmca: false,
            Warning: string.Join(" ", warnings));
    }

    /// <summary>Runs an LLM analysis for a preview result without persisting the link or history.</summary>
    public async Task<ImportPreviewResult> AnalyzeImportPreviewAsync(
        ImportPreviewResult loaded,
        LlmProviderConfig provider,
        AnalysisContext context,
        CancellationToken ct = default)
    {
        if (loaded.GitHubDmca)
            return loaded;

        try
        {
            var result = await RunLlmAsync(
                loaded.Draft,
                loaded.Page,
                loaded.Repo,
                loaded.ReadmeExcerpt,
                provider,
                context,
                ct).ConfigureAwait(false);
            return loaded with
            {
                Analysis = result,
                ProviderName = provider.Name,
                Model = provider.Model,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AnalysisFailedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = context.Chinese
                ? $"分析失败：{LlmErrors.Sanitize(ex.Message, provider.ApiKey)}"
                : $"Analysis failed: {LlmErrors.Sanitize(ex.Message, provider.ApiKey)}";
            throw new AnalysisFailedException(message, ex);
        }
    }

    private async Task<AnalysisResult> RunLlmAsync(
        LinkRecord link,
        PageMetadata? page,
        GitHubRepoInfo? repoInfo,
        string? readme,
        LlmProviderConfig provider,
        AnalysisContext context,
        CancellationToken ct)
    {
        var chinese = context.Chinese;
        var instructions = LinkAnalysisPromptBuilder.BuildInstructions(context.Language, context.Categories, context.CustomPrompt);
        var userInput = LinkAnalysisPromptBuilder.ApplyContextBudget(
            LinkAnalysisPromptBuilder.BuildInput(link, page, repoInfo, readme, context.Language),
            provider.ContextLength);

        AnalysisResult result;
        try
        {
            var raw = await CompleteWithAiGateAsync(provider, context.Proxy, instructions, userInput, ct).ConfigureAwait(false);
            try
            {
                result = AnalysisResponseParser.Parse(raw);
            }
            catch (AnalysisParseException)
            {
                // One repair attempt: ask the model to reformat its previous answer as strict JSON.
                var repaired = await CompleteWithAiGateAsync(
                    provider,
                    context.Proxy,
                    instructions,
                    LinkAnalysisPromptBuilder.BuildRepairInput(raw),
                    ct).ConfigureAwait(false);
                try
                {
                    result = AnalysisResponseParser.Parse(repaired);
                }
                catch (AnalysisParseException ex)
                {
                    throw new LlmRequestException(LlmErrorKind.InvalidResponse, ex.Message, inner: ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LlmRequestException ex)
        {
            throw new AnalysisFailedException(LlmErrors.Describe(ex, chinese), ex);
        }

        if (string.IsNullOrWhiteSpace(result.Summary))
            throw new AnalysisFailedException(LlmErrors.Describe(
                new LlmRequestException(LlmErrorKind.InvalidResponse, "Empty summary."), chinese));

        return result;
    }

    private async Task<string> CompleteWithAiGateAsync(
        LlmProviderConfig provider,
        ProxyOptions proxy,
        string instructions,
        string input,
        CancellationToken ct)
    {
        await _aiGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var task = _analyzer.CompleteAsync(provider, proxy, instructions, input, ct);
            try
            {
                return await task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _ = task.ContinueWith(
                    completed => _ = completed.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                throw;
            }
        }
        finally
        {
            _aiGate.Release();
        }
    }

    /// <summary>Refreshes GitHub metadata and deterministic GitHub tags without invoking the LLM.</summary>
    public async Task<string> SyncGitHubAsync(LinkRecord link, string? token, bool chinese, CancellationToken ct = default)
    {
        if (!GitHubUrl.TryParseRepo(link.Url, out var owner, out var repo))
            throw new InvalidOperationException(chinese ? "该链接不是 GitHub 仓库地址。" : "This link is not a GitHub repository URL.");

        try
        {
            var info = await _github.GetRepositoryAsync(owner, repo, token, ct).ConfigureAwait(false);
            var activity = await _github.GetLatestActivityAsync(owner, repo, token, info.DefaultBranch, ct).ConfigureAwait(false);
            info = info.WithActivity(activity);
            LinkFactory.ApplyGitHubInfo(link, info);
            await _repository.UpdateGitHubAsync(link.Id, info, ct: ct).ConfigureAwait(false);
            return string.Empty;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GitHubApiException ex) when (ex.IsDmca)
        {
            await _repository.MarkGitHubDmcaAsync(link.Id, ct).ConfigureAwait(false);
            link.GitHubDmca = true;
            link.AnalysisStatus = AnalysisStatus.Skipped;
            link.AnalysisError = string.Empty;
            var refreshed = await _repository.GetLinkAsync(link.Id, CancellationToken.None).ConfigureAwait(false);
            if (refreshed is not null)
                link.Tags = refreshed.Tags;
            throw new AnalysisFailedException(GitHubErrors.Describe(ex, chinese), ex);
        }
        catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            var message = GitHubErrors.Describe(ex, chinese);
            throw new AnalysisFailedException(message, ex);
        }
    }

    private async Task PersistFailureAsync(LinkRecord link, string message)
    {
        link.AnalysisStatus = AnalysisStatus.Failed;
        link.AnalysisError = message;
        await SafeSetStateAsync(link.Id, AnalysisStatus.Failed, message).ConfigureAwait(false);
    }

    private async Task SafeSetStateAsync(string linkId, AnalysisStatus status, string error)
    {
        try
        {
            await _repository.SetAnalysisStateAsync(linkId, status, error, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Never mask the original analysis error with a secondary persistence error.
        }
    }
}
