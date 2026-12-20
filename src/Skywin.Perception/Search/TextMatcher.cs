using System.Globalization;
using System.Text;

namespace Skywin.Perception.Search;

/// <summary>
/// Scores how well some on-screen text matches what the user or model asked for, the way a
/// person reading the screen would: exact words beat a substring, a substring beats the
/// same words in another order, and a near-miss spelling ("Sam Lea") still counts a little.
/// </summary>
public static class TextMatcher
{
    /// <summary>
    /// 0 (no match) to 100 (exactly the same words). 90: starts with the query as whole words;
    /// 85: contains it as whole words; 70: contains it inside a word; 60: all words in any order;
    /// about 48-58: a close spelling.
    /// </summary>
    public static int Score(string query, string candidate)
    {
        var q = Normalize(query);
        var c = Normalize(candidate);
        if (q.Length == 0 || c.Length == 0)
        {
            return 0;
        }

        if (c == q)
        {
            return 100;
        }

        if ((" " + c + " ").Contains(" " + q + " ", StringComparison.Ordinal))
        {
            return c.StartsWith(q + " ", StringComparison.Ordinal) ? 90 : 85;
        }

        if (c.Contains(q, StringComparison.Ordinal))
        {
            return 70;
        }

        var qWords = q.Split(' ');
        var cWords = c.Split(' ');
        if (qWords.All(w => cWords.Contains(w, StringComparer.Ordinal)))
        {
            return 60;
        }

        // Close spelling: compare with every run of the same number of words.
        var best = cWords.Length < qWords.Length ? Similarity(q, c) : 0;
        for (var i = 0; i + qWords.Length <= cWords.Length; i++)
        {
            best = Math.Max(best, Similarity(q, string.Join(' ', cWords, i, qWords.Length)));
        }

        return best >= 0.8 ? (int)Math.Round(best * 58) : 0;
    }

    /// <summary>
    /// True when a short query (one or two words) is only a small part of a longer label, not at
    /// its start: "more" in "Control your music, videos, and more". A person looking for "...more"
    /// doesn't read that as the thing they meant.
    /// </summary>
    public static bool IsFragment(string query, string candidate)
    {
        var q = Normalize(query);
        var c = Normalize(candidate);
        if (q.Length == 0 || c == q || c.StartsWith(q + " ", StringComparison.Ordinal))
        {
            return false;
        }

        var queryWords = q.Split(' ').Length;
        return queryWords <= 2 && c.Split(' ').Length >= queryWords + 3;
    }

    /// <summary>Lower case, letters and digits only, single spaces.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length);
        var space = true;
        foreach (var ch in text.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
                space = false;
            }
            else if (!space)
            {
                sb.Append(' ');
                space = true;
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>1 for equal strings, falling with edit distance.</summary>
    public static double Similarity(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var longest = Math.Max(a.Length, b.Length);
        return longest == 0 ? 1 : 1 - ((double)Distance(a, b) / longest);
    }

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            (prev, cur) = (cur, prev);
        }

        return prev[b.Length];
    }
}
