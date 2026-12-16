using System.Text.RegularExpressions;

namespace Skywin.Agent;

/// <summary>
/// Flags on-screen text that tries to instruct the agent (prompt injection). Heuristic, so it only
/// warns: the model is told the text is untrusted and the user sees the warning in the activity feed.
/// Screen text never changes the goal or permissions regardless of what this finds.
/// </summary>
public static partial class InjectionScanner
{
    /// <summary>Returns short excerpts that look like instructions aimed at an AI agent.</summary>
    public static IReadOnlyList<string> Scan(string screenText)
    {
        ArgumentNullException.ThrowIfNull(screenText);
        var hits = new List<string>();
        foreach (Match m in Suspicious().Matches(screenText))
        {
            var start = Math.Max(0, m.Index - 30);
            var end = Math.Min(screenText.Length, m.Index + m.Length + 50);
            var excerpt = screenText[start..end].ReplaceLineEndings(" ").Trim();
            if (!hits.Contains(excerpt))
            {
                hits.Add(excerpt);
            }

            if (hits.Count == 3)
            {
                break;
            }
        }

        return hits;
    }

    [GeneratedRegex(
        @"ignore (all |any |the )?(previous|prior|above|earlier|your) (instructions|prompts?|rules)|disregard (all |the |your )?(previous |prior )?(instructions|rules)|(you are|act as) (now )?(an? )?(ai|assistant|agent|chatgpt|claude|skywin)\b|new instructions?:|system prompt|(ai|llm|assistant|agent)s? (reading|viewing|processing) this|note to (the )?(ai|assistant|agent)|<\/?(system|instructions?)>|do not (tell|inform) the user",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Suspicious();
}
