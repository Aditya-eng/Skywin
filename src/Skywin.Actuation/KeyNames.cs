using System.Globalization;

namespace Skywin.Actuation;

/// <summary>Parses chords like <c>ctrl+shift+s</c> into virtual-key codes.</summary>
public static class KeyNames
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["menu"] = 0x12,
        ["win"] = 0x5B, ["windows"] = 0x5B, ["meta"] = 0x5B, ["cmd"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = 0x09,
        ["space"] = 0x20, ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["capslock"] = 0x14, ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["apps"] = 0x5D, ["contextmenu"] = 0x5D,
        ["plus"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE, ["slash"] = 0xBF,
        ["semicolon"] = 0xBA, ["quote"] = 0xDE, ["backquote"] = 0xC0, ["bracketleft"] = 0xDB, ["bracketright"] = 0xDD,
        ["backslash"] = 0xDC, ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["mute"] = 0xAD,
    };

    private static readonly HashSet<int> Modifiers = [0x11, 0x10, 0x12, 0x5B];

    /// <summary>Parses a chord. Modifiers come first in the result; throws on unknown keys.</summary>
    public static IReadOnlyList<int> Parse(string chord)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chord);
        var parts = chord.Replace(" ", string.Empty, StringComparison.Ordinal).Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (chord.EndsWith("++", StringComparison.Ordinal))
        {
            parts = [.. parts, "plus"];
        }

        var keys = parts.Select(Key).ToList();
        if (keys.Count(k => !Modifiers.Contains(k)) > 1)
        {
            throw new FormatException($"\"{chord}\": a chord has modifiers and at most one other key");
        }

        return keys.OrderBy(k => Modifiers.Contains(k) ? 0 : 1).ToList();
    }

    /// <summary>True for Ctrl, Shift, Alt and Win.</summary>
    public static bool IsModifier(int vk) => Modifiers.Contains(vk);

    private static int Key(string name)
    {
        if (Named.TryGetValue(name, out var vk))
        {
            return vk;
        }

        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]))
        {
            return char.ToUpperInvariant(name[0]);
        }

        if (name.Length is >= 2 and <= 3 && (name[0] is 'f' or 'F')
            && int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
        {
            return 0x70 + f - 1;
        }

        throw new FormatException($"unknown key \"{name}\"");
    }
}
