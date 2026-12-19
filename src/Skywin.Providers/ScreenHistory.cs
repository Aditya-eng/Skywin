using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Skywin.Providers;

/// <summary>
/// Keeps the conversation small. A page like YouTube is many thousand tokens per screen, and
/// sending every earlier screen on every turn runs into per-minute token limits within a minute.
/// Only the newest full screen and what came after it are kept (at least the last two); earlier
/// screens shrink to their header line, and only the newest screenshot is kept.
/// </summary>
public static partial class ScreenHistory
{
    /// <summary>Replaces old screens in user messages (string or text-part content) in place.</summary>
    public static void Elide(JsonArray messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var texts = new List<(JsonNode Owner, string Key, string Text)>();
        var images = new List<(JsonArray Parts, JsonNode Part)>();
        foreach (var m in messages)
        {
            if (m is not JsonObject msg || (string?)msg["role"] is not ("user" or "tool"))
            {
                continue;
            }

            switch (msg["content"])
            {
                case JsonValue v when v.TryGetValue<string>(out var t):
                    texts.Add((msg, "content", t));
                    break;
                case JsonArray parts:
                    foreach (var p in parts)
                    {
                        if (p is JsonObject part && (string?)part["type"] == "text" && part["text"]?.GetValue<string>() is { } pt)
                        {
                            texts.Add((part, "text", pt));
                        }
                        else if (p is JsonObject img && (string?)img["type"] == "image_url")
                        {
                            images.Add((parts, img));
                        }
                    }

                    break;
            }
        }

        // Screens, oldest first: (text index, match).
        var screens = texts.SelectMany((t, i) => Screen().Matches(t.Text).Select(m => (Index: i, Match: m))).ToList();
        var lastFull = screens.FindLastIndex(s => s.Match.Groups["head"].Value.Contains("view=\"full\"", StringComparison.Ordinal));
        var keepFrom = Math.Min(lastFull < 0 ? screens.Count : lastFull, Math.Max(0, screens.Count - 2));
        var drop = screens.Take(keepFrom).Where(s => !s.Match.Groups["head"].Value.Contains("view=\"omitted\"", StringComparison.Ordinal)).ToList();
        foreach (var group in drop.GroupBy(s => s.Index))
        {
            var (owner, key, text) = texts[group.Key];
            foreach (var s in group.OrderByDescending(s => s.Match.Index))
            {
                var head = Regex.Replace(s.Match.Groups["head"].Value, "view=\"[a-z]+\"", "view=\"omitted\"");
                text = text[..s.Match.Index] + head + "(older screen omitted)</screen>" + text[(s.Match.Index + s.Match.Length)..];
            }

            owner[key] = text;
        }

        foreach (var (parts, img) in images.Take(Math.Max(0, images.Count - 1)))
        {
            parts.Remove(img);
        }
    }

    [GeneratedRegex("(?<head><screen\\b[^>]*>)(?<body>.*?)</screen>", RegexOptions.Singleline)]
    private static partial Regex Screen();
}
