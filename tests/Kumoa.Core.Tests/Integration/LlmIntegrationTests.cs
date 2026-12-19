using Kumoa.Core.Llm;
using Kumoa.Core.Models;
using Kumoa.Core.Networking;

namespace Kumoa.Core.Tests.Integration;

/// <summary>
/// Opt-in smoke test against a real OpenAI-compatible endpoint. Configure:
///   KUMOA_TEST_LLM_BASEURL, KUMOA_TEST_LLM_KEY, KUMOA_TEST_LLM_MODEL
///   and optionally KUMOA_TEST_PROXY_URL (e.g. http://127.0.0.1:7890 or socks5://127.0.0.1:1080).
/// The test is a no-op when these environment variables are absent, so normal runs stay offline.
/// </summary>
public class LlmIntegrationTests
{
    [Fact]
    public async Task MafLinkAnalyzer_CompletesAgainstConfiguredOpenAiCompatibleEndpoint()
    {
        var baseUrl = Environment.GetEnvironmentVariable("KUMOA_TEST_LLM_BASEURL");
        var apiKey = Environment.GetEnvironmentVariable("KUMOA_TEST_LLM_KEY");
        var model = Environment.GetEnvironmentVariable("KUMOA_TEST_LLM_MODEL");
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
            return;

        var proxy = new ProxyOptions(Environment.GetEnvironmentVariable("KUMOA_TEST_PROXY_URL") ?? string.Empty, BypassLocal: false);
        var analyzer = new MafLinkAnalyzer();
        var result = await analyzer.TestAsync(
            new LlmProviderConfig { Name = "Integration", BaseUrl = baseUrl, ApiKey = apiKey, Model = model },
            proxy,
            chinese: false);

        Assert.True(result.Success, result.Message);
        Assert.Contains("OK", result.Reply, StringComparison.OrdinalIgnoreCase);
    }
}
