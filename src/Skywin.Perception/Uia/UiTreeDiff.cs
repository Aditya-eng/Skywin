using System.Text;

namespace Skywin.Perception.Uia;

/// <summary>
/// Compares two formatted snapshots of the same window by element id, so the model
/// can be sent only what changed: <c>+</c> added, <c>-</c> removed, <c>~</c> changed.
/// </summary>
public static class UiTreeDiff
{
    /// <summary>Returns the diff text, or an empty string when nothing visible changed.</summary>
    public static string Diff(UiNode before, UiNode after, FormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        options ??= new FormatOptions();

        var old = UiTreeFormatter.Lines(before, options, out _).ToDictionary(l => l.Id, l => l.Text);
        var now = UiTreeFormatter.Lines(after, options, out _);
        var sb = new StringBuilder();

        foreach (var (_, id, text) in now)
        {
            if (!old.Remove(id, out var previous))
            {
                sb.Append("+ ").Append(text).Append('\n');
            }
            else if (previous != text)
            {
                sb.Append("~ ").Append(text).Append('\n');
            }
        }

        foreach (var removed in old.Values)
        {
            sb.Append("- ").Append(removed).Append('\n');
        }

        return sb.ToString();
    }
}
