using System.ClientModel;
using System.Net;
using System.Text.Json;
using Kumoa.Core.Services;

namespace Kumoa.Core.Llm;

public enum LlmErrorKind
{
    Authentication,
    NotFound,
    RateLimited,
    Timeout,
    Network,
    Server,
    InvalidResponse,
    Unknown,
}

public sealed class LlmRequestException : Exception
{
    public LlmRequestException(LlmErrorKind kind, string detail, int? statusCode = null, Exception? inner = null)
        : base(string.IsNullOrWhiteSpace(detail) ? kind.ToString() : detail, inner)
    {
        Kind = kind;
        Detail = detail;
        StatusCode = statusCode;
    }

    public LlmErrorKind Kind { get; }
    public string Detail { get; }
    public int? StatusCode { get; }
}

public static class LlmErrors
{
    public static Exception Wrap(Exception exception, string? apiKey)
    {
        if (exception is LlmRequestException or OperationCanceledException)
            return exception;

        var detail = Sanitize(ExtractDetail(exception), apiKey);

        if (exception is ClientResultException clientException)
        {
            var status = clientException.Status;
            var kind = status switch
            {
                401 or 403 => LlmErrorKind.Authentication,
                404 => LlmErrorKind.NotFound,
                429 => LlmErrorKind.RateLimited,
                >= 500 => LlmErrorKind.Server,
                _ => LlmErrorKind.Unknown,
            };
            return new LlmRequestException(kind, detail, status, exception);
        }

        if (exception is HttpRequestException)
            return new LlmRequestException(LlmErrorKind.Network, detail, inner: exception);
        if (exception is TaskCanceledException or TimeoutException)
            return new LlmRequestException(LlmErrorKind.Timeout, detail, inner: exception);
        return new LlmRequestException(LlmErrorKind.Unknown, detail, inner: exception);
    }

    public static string Describe(Exception exception, bool chinese)
    {
        var known = exception as LlmRequestException;
        var kind = known?.Kind ?? LlmErrorKind.Unknown;
        var detail = known?.Detail ?? Sanitize(exception.Message, null);
        if (detail.Length > 240)
            detail = detail[..240] + "…";

        var summary = kind switch
        {
            LlmErrorKind.Authentication => chinese
                ? "认证失败，请检查 API Key 是否正确。"
                : "Authentication failed. Check the API key.",
            LlmErrorKind.NotFound => chinese
                ? "接口或模型不存在 (404)，请检查 Base URL 和模型名称。"
                : "Endpoint or model not found (404). Check the base URL and model name.",
            LlmErrorKind.RateLimited => chinese
                ? "请求过于频繁或额度不足 (429)，请稍后重试。"
                : "Rate limited or out of quota (429). Try again later.",
            LlmErrorKind.Timeout => chinese
                ? "LLM 请求超时，请检查网络或稍后重试。"
                : "The LLM request timed out. Check the network and try again.",
            LlmErrorKind.Network => chinese
                ? "无法连接到 LLM 服务，请检查 Base URL 与网络。"
                : "Could not reach the LLM service. Check the base URL and network.",
            LlmErrorKind.Server => chinese
                ? $"LLM 服务暂时不可用{(known?.StatusCode is int s ? $" (HTTP {s})" : string.Empty)}，请稍后重试。"
                : $"The LLM service is temporarily unavailable{(known?.StatusCode is int s2 ? $" (HTTP {s2})" : string.Empty)}. Try again later.",
            LlmErrorKind.InvalidResponse => chinese
                ? "模型返回的内容无法解析为有效的 JSON，请尝试更换模型。"
                : "The model did not return valid JSON. Try another model.",
            _ => chinese ? "分析失败" : "Analysis failed",
        };

        if ((kind is LlmErrorKind.Unknown or LlmErrorKind.InvalidResponse or LlmErrorKind.Server) && detail.Length > 0)
            return $"{summary}: {detail}";
        return summary;
    }

    public static LlmErrorKind KindFromStatus(int status) => status switch
    {
        401 or 403 => LlmErrorKind.Authentication,
        404 => LlmErrorKind.NotFound,
        429 => LlmErrorKind.RateLimited,
        >= 500 => LlmErrorKind.Server,
        _ => LlmErrorKind.Unknown,
    };

    public static string Sanitize(string text, string? apiKey)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var sanitized = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (!string.IsNullOrWhiteSpace(apiKey) && apiKey.Length >= 4)
            sanitized = sanitized.Replace(apiKey, "***", StringComparison.Ordinal);
        return sanitized;
    }

    private static string ExtractDetail(Exception exception)
    {
        if (exception is ClientResultException clientException)
        {
            try
            {
                var body = clientException.GetRawResponse()?.Content?.ToString();
                if (!string.IsNullOrWhiteSpace(body))
                {
                    using var document = JsonDocument.Parse(body);
                    if (document.RootElement.TryGetProperty("error", out var error))
                    {
                        if (error.ValueKind == JsonValueKind.String)
                            return error.GetString() ?? string.Empty;
                        if (error.ValueKind == JsonValueKind.Object &&
                            error.TryGetProperty("message", out var message) &&
                            message.ValueKind == JsonValueKind.String)
                            return message.GetString() ?? string.Empty;
                    }

                    if (document.RootElement.TryGetProperty("message", out var rootMessage) &&
                        rootMessage.ValueKind == JsonValueKind.String)
                        return rootMessage.GetString() ?? string.Empty;
                }
            }
            catch (JsonException)
            {
                // Fall through to exception message.
            }

            return clientException.Message;
        }

        return exception.Message;
    }
}

public static class GitHubErrors
{
    public static string Describe(Exception exception, bool chinese)
    {
        if (exception is GitHubApiException githubException)
        {
            if (githubException.IsDmca)
            {
                return chinese
                    ? "该仓库因 DMCA 投诉已被 GitHub 禁止访问，已跳过 AI 分析。"
                    : "This repository is unavailable due to a GitHub DMCA takedown; AI analysis was skipped.";
            }

            if (githubException.IsSecondaryRateLimit)
            {
                return chinese
                    ? "已触发 GitHub 次级速率限制（短时间请求过于频繁；主配额仍有剩余），已等待并自动重试仍失败，请稍后再试。"
                    : "GitHub secondary rate limit triggered (too many requests in a short time; the primary hourly quota still has remaining requests). Waited and retried automatically but still failed; try again later.";
            }

            if ((githubException.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) &&
                githubException.IsRateLimited)
            {
                var resetSuffix = githubException.RateLimitReset is { } reset
                    ? (chinese ? $"（约 {reset.ToLocalTime():HH:mm} 重置）" : $" (resets around {reset.ToLocalTime():HH:mm})")
                    : string.Empty;
                return chinese
                    ? $"GitHub API 每小时配额已用尽{resetSuffix}，请等待配额重置后再试。"
                    : $"GitHub API hourly rate limit exceeded{resetSuffix}. Wait for the quota to reset and try again.";
            }

            return githubException.StatusCode switch
            {
                HttpStatusCode.Unauthorized => chinese
                    ? "GitHub Token 无效或已过期，请在设置中更新。"
                    : "The GitHub token is invalid or expired. Update it in Settings.",
                HttpStatusCode.Forbidden => chinese
                    ? "GitHub 拒绝访问该仓库。"
                    : "GitHub denied access to this repository.",
                HttpStatusCode.NotFound => chinese
                    ? "在 GitHub 上找不到该仓库（可能是私有仓库或已删除）。"
                    : "Repository not found on GitHub (it may be private or deleted).",
                HttpStatusCode.TooManyRequests => chinese
                    ? "GitHub API 请求过于频繁，请稍后重试。"
                    : "GitHub API is rate limited. Try again later.",
                _ => chinese
                    ? $"GitHub 请求失败：{LlmErrors.Sanitize(githubException.Message, null)}"
                    : $"GitHub request failed: {LlmErrors.Sanitize(githubException.Message, null)}",
            };
        }

        if (exception is OperationCanceledException or TimeoutException)
        {
            return chinese ? "GitHub 请求超时，请稍后重试。" : "The GitHub request timed out. Try again later.";
        }

        if (exception is HttpRequestException)
        {
            return chinese
                ? "无法连接到 GitHub，请检查网络。"
                : "Could not reach GitHub. Check the network connection.";
        }

        return chinese ? "GitHub 同步失败。" : "GitHub sync failed.";
    }
}
