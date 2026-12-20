using System.Text.RegularExpressions;

namespace Skywin.Agent;

/// <summary>
/// Catches made-up web addresses. A model that can't find a video sometimes "remembers" a link
/// like youtube.com/watch?v=R9K46w1EFWg and opens it: a random video, presented as the right
/// one. An address part that looks like an ID (letters and digits mixed, six or more) must have
/// appeared somewhere in the task: the request, the screen, or a tool result.
/// </summary>
public static partial class LinkCheck
{
    /// <summary>The first ID-like part of <paramref name="address"/> that is not in <paramref name="seen"/>, or null.</summary>
    public static string? UnseenId(string? address, string seen)
    {
        if (string.IsNullOrWhiteSpace(address) || !LooksLikeWebAddress(address))
        {
            return null;
        }

        seen ??= string.Empty;
        var start = address.IndexOf("://", StringComparison.Ordinal);
        var rest = start >= 0 ? address[(start + 3)..] : address;
        var path = rest.IndexOfAny(['/', '?', '#']);
        if (path < 0)
        {
            return null; // just a site: nothing to make up
        }

        foreach (var part in Parts(rest[path..]))
        {
            foreach (Match m in Token().Matches(part))
            {
                if (IsId(m.Value) && !seen.Contains(m.Value, StringComparison.Ordinal))
                {
                    return m.Value;
                }
            }
        }

        return null;
    }

    // Search words are the model's own to choose ("iphone17 review"): only paths, IDs in the
    // query and the fragment are checked.
    private static readonly HashSet<string> SearchKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "q", "query", "search_query", "search", "k", "keywords", "text", "term", "p", "wd",
    };

    private static IEnumerable<string> Parts(string pathAndRest)
    {
        var hash = pathAndRest.IndexOf('#', StringComparison.Ordinal);
        var fragment = hash >= 0 ? pathAndRest[(hash + 1)..] : string.Empty;
        var beforeHash = hash >= 0 ? pathAndRest[..hash] : pathAndRest;
        var q = beforeHash.IndexOf('?', StringComparison.Ordinal);
        yield return q >= 0 ? beforeHash[..q] : beforeHash;
        if (q >= 0)
        {
            foreach (var pair in beforeHash[(q + 1)..].Split('&'))
            {
                var eq = pair.IndexOf('=', StringComparison.Ordinal);
                if (eq < 0 || !SearchKeys.Contains(pair[..eq]))
                {
                    yield return eq < 0 ? pair : pair[(eq + 1)..];
                }
            }
        }

        yield return fragment;
    }

    /// <summary>The message the model gets instead of opening the page.</summary>
    public static string Refusal(string id) =>
        $"Not opened: \"{id}\" in that address hasn't appeared on screen or in the task, so it is probably made up. Don't guess addresses: open a page you know (the site, a channel's videos page, a search) and click the item you see there.";

    private static bool LooksLikeWebAddress(string s) =>
        s.Contains("://", StringComparison.Ordinal) || WebHost().IsMatch(s);

    /// <summary>Some part between - or _ mixes letters and digits and is six or more long (8XmxKPJDGU0, B08N5WRWNW), unlike slugs and dates (iphone-17-review, 2026-12-20).</summary>
    private static bool IsId(string token)
    {
        foreach (var part in token.Split('-', '_'))
        {
            if (part.Length >= 6 && part.Any(char.IsAsciiDigit) && part.Any(char.IsAsciiLetter))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"[A-Za-z0-9_\-]{6,}")]
    private static partial Regex Token();

    [GeneratedRegex(@"^(www\.)?[a-z0-9\-]+(\.[a-z0-9\-]+)*\.[a-z]{2,}([/?#:]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex WebHost();
}
