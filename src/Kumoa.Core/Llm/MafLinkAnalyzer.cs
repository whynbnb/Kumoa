using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;
using Microsoft.Agents.AI;
using OpenAI;
using OpenAI.Chat;

namespace Kumoa.Core.Llm;

public interface ILinkAnalyzer
{
    Task<string> CompleteAsync(LlmProviderConfig provider, ProxyOptions proxy, string instructions, string input, CancellationToken ct = default);
    Task<LlmProviderTestResult> TestAsync(LlmProviderConfig provider, ProxyOptions proxy, bool chinese, CancellationToken ct = default);
}

/// <summary>
/// Microsoft Agent Framework (MAF) powered analyzer. Each call creates a MAF AIAgent
/// backed by an OpenAI-compatible Chat Completions client, which keeps custom base URLs,
/// API keys and models fully configurable.
/// </summary>
public sealed class MafLinkAnalyzer : ILinkAnalyzer
{
    public async Task<string> CompleteAsync(LlmProviderConfig provider, ProxyOptions proxy, string instructions, string input, CancellationToken ct = default)
    {
        try
        {
            var endpoint = LlmEndpoint.NormalizeBaseUrl(provider.BaseUrl);
            using var httpClient = ProxyHttpClientFactory.CreateHttpClient(proxy, TimeSpan.FromSeconds(150));
            var options = new OpenAIClientOptions
            {
                Endpoint = new Uri(endpoint),
                NetworkTimeout = TimeSpan.FromSeconds(120),
                Transport = new HttpClientPipelineTransport(httpClient),
            };

            var client = new OpenAIClient(new ApiKeyCredential(provider.ApiKey.Trim()), options);
            var chatClient = client.GetChatClient(provider.Model.Trim());
            var chatOptions = new Microsoft.Extensions.AI.ChatOptions
            {
                Instructions = instructions,
                Temperature = provider.Temperature is double temperature ? (float)temperature : null,
            };
            AIAgent agent = chatClient.AsAIAgent(new ChatClientAgentOptions
            {
                Name = "KumoaLinkAnalyst",
                Description = "Analyses saved bookmarks and returns structured tags and summaries.",
                ChatOptions = chatOptions,
            });

            var runTask = agent.RunAsync(input, cancellationToken: ct);
            AgentResponse response;
            try
            {
                // WaitAsync guarantees prompt cancellation even if a transport ignores the token.
                response = await runTask.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                ObserveFault(runTask);
                throw;
            }
            return response.Text ?? string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw LlmErrors.Wrap(ex, provider.ApiKey);
        }
    }

    private static void ObserveFault(Task task)
    {
        _ = task.ContinueWith(
            completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public async Task<LlmProviderTestResult> TestAsync(LlmProviderConfig provider, ProxyOptions proxy, bool chinese, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var reply = await CompleteAsync(
                provider,
                proxy,
                "You are a connection tester. Reply with the single word OK and nothing else.",
                "Reply with OK.",
                timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            var trimmed = reply.Trim();
            var success = trimmed.Length > 0;
            return new LlmProviderTestResult(
                success,
                success
                    ? (chinese ? "连接成功，模型已响应。" : "Connection succeeded. The model responded.")
                    : (chinese ? "模型返回了空响应。" : "The model returned an empty response."),
                stopwatch.Elapsed,
                trimmed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            stopwatch.Stop();
            var timeoutException = new LlmRequestException(LlmErrorKind.Timeout, "Request timed out after 45 seconds.");
            return new LlmProviderTestResult(false, LlmErrors.Describe(timeoutException, chinese), stopwatch.Elapsed, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new LlmProviderTestResult(false, LlmErrors.Describe(ex, chinese), stopwatch.Elapsed, string.Empty);
        }
    }
}
