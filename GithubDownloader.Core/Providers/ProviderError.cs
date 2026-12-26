using System.Globalization;
using System.Net;
using System.Text.Json;

namespace GithubDownloader.Core.Providers;

/// <summary>A platform could not be reached or refused a request. The message is meant for the user.</summary>
public sealed class ProviderException(string message) : Exception(message);

/// <summary>Creates actionable diagnostics without exposing response bodies, URLs, or credentials.</summary>
internal static class ProviderError
{
    internal static async Task<string> DescribeAsync(HttpResponseMessage? response, ProviderInstance instance)
    {
        string name = instance.DisplayName;
        if (response is null)
            return $"No response from {name}. Check your connection; the request may have timed out.";

        int status = (int)response.StatusCode;
        bool primaryLimit = LimitNumber(response, "remaining") == 0;
        bool limited = response.StatusCode == HttpStatusCode.TooManyRequests
            || response.StatusCode == HttpStatusCode.Forbidden
                && (primaryLimit || response.Headers.Contains("Retry-After") || await HasRateLimitMessageAsync(response));
        if (limited)
        {
            long? limit = LimitNumber(response, "limit");
            string quota = primaryLimit && limit is > 0 ? $"; 0 of {limit.Value} requests remaining" : "";
            string retry = RetryAdvice(response, primaryLimit);
            return $"{name} API rate limit exceeded (HTTP {status}{quota}). {retry} "
                + $"For a higher limit on unauthenticated requests, configure {(instance.Kind == ProviderKind.GitHub ? "a GitHub personal access token" : "an access token for this server")}.";
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => $"{name} authentication failed (HTTP 401). Check whether your access token for it is missing, invalid, expired, or revoked.",
            HttpStatusCode.Forbidden => $"{name} denied access (HTTP 403). Check your token permissions and repository access.",
            HttpStatusCode.NotFound => $"The repository or its releases were not found on {name} (HTTP 404). Check the repository name and token access for private repositories.",
            _ when status >= 500 => $"{name} is temporarily unavailable (HTTP {status}). Try again later.",
            _ => $"{name} API request failed (HTTP {status})."
        };
    }

    internal static string InvalidAnswer(ProviderInstance instance) => $"{instance.DisplayName} sent an answer that is not understood. Check the address and the platform.";

    private static string RetryAdvice(HttpResponseMessage response, bool primaryLimit)
    {
        if (response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values))
        {
            string value = values.FirstOrDefault() ?? "";
            if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) && seconds >= 0)
                return $"Retry after {seconds.ToString(CultureInfo.InvariantCulture)} seconds.";
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset retry))
                return $"Retry after {retry.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz} (local time).";
        }
        long? reset = LimitNumber(response, "reset");
        if (primaryLimit && reset.HasValue)
        {
            try
            {
                DateTimeOffset local = DateTimeOffset.FromUnixTimeSeconds(reset.Value).ToLocalTime();
                return $"Retry after {local:yyyy-MM-dd HH:mm:ss zzz} (local time).";
            }
            catch (ArgumentOutOfRangeException) { /* Ignore a malformed server timestamp. */ }
        }
        return "Wait at least one minute before retrying; if still limited, wait longer.";
    }

    /// <summary>GitHub and GitLab name their headers differently.</summary>
    private static long? LimitNumber(HttpResponseMessage response, string name) =>
        HeaderNumber(response, "x-ratelimit-" + name) ?? HeaderNumber(response, "ratelimit-" + name);

    private static long? HeaderNumber(HttpResponseMessage response, string name)
    {
        return response.Headers.TryGetValues(name, out IEnumerable<string>? values)
            && long.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out long number)
            ? number : null;
    }

    private static async Task<bool> HasRateLimitMessageAsync(HttpResponseMessage response)
    {
        try
        {
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.ValueKind == JsonValueKind.Object
                && body.RootElement.TryGetProperty("message", out JsonElement message)
                && message.ValueKind == JsonValueKind.String
                && message.GetString()!.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is JsonException or HttpRequestException or IOException)
        {
            return false;
        }
    }
}
