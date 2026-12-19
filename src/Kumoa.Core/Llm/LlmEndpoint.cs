using Kumoa.Core.Models;

namespace Kumoa.Core.Llm;

public enum LlmValidationError
{
    None,
    NameRequired,
    BaseUrlInvalid,
    ApiKeyRequired,
    ModelRequired,
}

public static class LlmEndpoint
{
    /// <summary>
    /// Normalizes a user-supplied OpenAI-compatible base URL. Bare hosts get the common
    /// "/v1" suffix; URLs that already carry a path are kept as entered.
    /// </summary>
    public static string NormalizeBaseUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Base URL is required.", nameof(raw));

        var candidate = raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Base URL must be an absolute http(s) address.", nameof(raw));

        var builder = new UriBuilder(uri)
        {
            Query = string.Empty,
            Fragment = string.Empty,
        };
        var path = builder.Path.TrimEnd('/');
        if (string.IsNullOrEmpty(path))
            path = "/v1";
        builder.Path = path;
        return builder.Uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/');
    }

    public static LlmValidationError Validate(LlmProviderConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Name))
            return LlmValidationError.NameRequired;
        if (string.IsNullOrWhiteSpace(config.BaseUrl) ||
            !Uri.TryCreate(config.BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return LlmValidationError.BaseUrlInvalid;
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            return LlmValidationError.ApiKeyRequired;
        if (string.IsNullOrWhiteSpace(config.Model))
            return LlmValidationError.ModelRequired;
        return LlmValidationError.None;
    }
}
