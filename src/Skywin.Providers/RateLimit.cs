using System.Globalization;
using System.Text.RegularExpressions;

namespace Skywin.Providers;

/// <summary>How long to wait after a rate-limit or overload reply, and how to describe one.</summary>
public static partial class RateLimit
{
    /// <summary>The most time one request may spend waiting for limits to reset.</summary>
    public static TimeSpan MaxTotalWait { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>Raised before each wait (for a status line).</summary>
    public static Action<TimeSpan>? Waiting { get; set; }

    /// <summary>The wait before retrying, or null when retrying won't help.</summary>
    public static TimeSpan? RetryDelay(int status, string body, TimeSpan? retryAfter, int attempt)
    {
        if (status is not (429 or 503) || attempt >= 5 || IsDailyQuota(body))
        {
            return null;
        }

        // Gemini: "retryDelay": "37s". OpenAI-style servers: the Retry-After header.
        var m = RetryDelayField().Match(body);
        var seconds = m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
            : retryAfter?.TotalSeconds ?? 5 * Math.Pow(2, attempt);
        return TimeSpan.FromSeconds(Math.Clamp(seconds + 1, 2, 65));
    }

    /// <summary>True when the reply is about a per-day quota, which a short wait won't reset.</summary>
    public static bool IsDailyQuota(string body) =>
        body.Contains("PerDay", StringComparison.OrdinalIgnoreCase) || body.Contains("per day", StringComparison.OrdinalIgnoreCase);

    /// <summary>A readable error.</summary>
    public static string Describe(int status, string provider, string body)
    {
        var head = status == 429
            ? IsDailyQuota(body) ? $"The model's daily quota is used up ({provider}). Try again tomorrow or use another model." : $"The model is rate limited ({provider}) and the limit didn't reset in time."
            : $"{status} from {provider}.";
        return $"{head} Details: {body[..Math.Min(body.Length, 400)]}";
    }

    [GeneratedRegex("\"retryDelay\"\\s*:\\s*\"([0-9.]+)s\"")]
    private static partial Regex RetryDelayField();
}
