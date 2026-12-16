using System.Globalization;
using System.Text;

namespace Skywin.Perception.Uia;

/// <summary>Options for <see cref="UiTreeFormatter"/>.</summary>
public sealed record FormatOptions
{
    /// <summary>Stop after this many emitted elements.</summary>
    public int MaxElements { get; init; } = 400;

    /// <summary>Longest name or value kept before truncating.</summary>
    public int MaxTextLength { get; init; } = 100;

    /// <summary>Append <c>@x,y,w,h</c> to each line.</summary>
    public bool IncludeBounds { get; init; } = true;
}

/// <summary>
/// Turns a UIA tree into compact text for the model: one line per useful element,
/// indented by depth, with unnamed layout containers, noise and duplicate labels removed.
/// </summary>
public static class UiTreeFormatter
{
    /// <summary>Formats a snapshot, starting with a header line for the window.</summary>
    public static string Format(UiSnapshot snapshot, FormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        options ??= new FormatOptions();
        var sb = new StringBuilder();
        var lines = Lines(snapshot.Root, options, out var omitted);
        sb.Append(CultureInfo.InvariantCulture, $"app={snapshot.ProcessName}\n");
        foreach (var (depth, _, text) in lines)
        {
            sb.Append(' ', depth).Append(text).Append('\n');
        }

        if (omitted > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"… {omitted} more elements not shown\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Emitted lines as (depth, element id, text without indentation). Shared with <see cref="UiTreeDiff"/>.
    /// </summary>
    public static IReadOnlyList<(int Depth, int Id, string Text)> Lines(UiNode root, FormatOptions options, out int omitted)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(options);
        var result = new List<(int, int, string)>();
        var skipped = 0;
        Walk(root, 0, null, options, result, ref skipped);
        omitted = skipped;
        return result;
    }

    /// <summary>One element as a line, e.g. <c>#12 button "Save" focused @10,20,80,24</c>.</summary>
    public static string Line(UiNode node, FormatOptions options)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(options);
        var sb = new StringBuilder();
        sb.Append('#').Append(node.Id.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(node.Role);

        if (node.Name.Length > 0)
        {
            sb.Append(" \"").Append(Clean(node.Name, options.MaxTextLength)).Append('"');
        }

        if ((node.State & UiState.Password) != 0)
        {
            sb.Append(" value=<hidden>");
        }
        else if (!string.IsNullOrEmpty(node.Value) && node.Value != node.Name)
        {
            sb.Append(" value=\"").Append(Clean(node.Value, options.MaxTextLength)).Append('"');
        }

        foreach (var (flag, word) in StateWords)
        {
            if ((node.State & flag) != 0)
            {
                sb.Append(' ').Append(word);
            }
        }

        if (options.IncludeBounds && !node.Bounds.IsEmpty)
        {
            var b = node.Bounds;
            sb.Append(CultureInfo.InvariantCulture, $" @{b.X},{b.Y},{b.Width},{b.Height}");
        }

        return sb.ToString();
    }

    private static readonly (UiState Flag, string Word)[] StateWords =
    [
        (UiState.Focused, "focused"),
        (UiState.Disabled, "disabled"),
        (UiState.Selected, "selected"),
        (UiState.Checked, "checked"),
        (UiState.Unchecked, "unchecked"),
        (UiState.Indeterminate, "mixed"),
        (UiState.Expanded, "expanded"),
        (UiState.Collapsed, "collapsed"),
        (UiState.ReadOnly, "readonly"),
    ];

    private static void Walk(UiNode node, int depth, UiNode? parent, FormatOptions options, List<(int, int, string)> output, ref int skipped)
    {
        if ((node.State & UiState.Offscreen) != 0 || ControlTypes.IsNoise(node.Role))
        {
            return;
        }

        var emit = !IsHidden(node, parent);
        if (emit)
        {
            if (output.Count >= options.MaxElements)
            {
                skipped += 1 + node.DescendantsAndSelf().Skip(1).Count();
                return;
            }

            output.Add((depth, node.Id, Line(node, options)));
        }

        var childDepth = emit ? depth + 1 : depth;
        foreach (var child in node.Children)
        {
            Walk(child, childDepth, emit ? node : parent, options, output, ref skipped);
        }
    }

    private static bool IsHidden(UiNode node, UiNode? parent)
    {
        // Unnamed layout containers add depth but no meaning.
        if (node.Name.Length == 0 && string.IsNullOrEmpty(node.Value) && ControlTypes.IsTransparentContainer(node.Role)
            && (node.State & UiState.Focused) == 0)
        {
            return true;
        }

        // A text label that just repeats its parent's name (common inside buttons and list items).
        return node.Role == "text" && node.Children.Count == 0 && parent is not null && node.Name == parent.Name;
    }

    private static string Clean(string text, int max)
    {
        var sb = new StringBuilder(Math.Min(text.Length, max + 16));
        var lastSpace = false;
        foreach (var ch in text)
        {
            var c = char.IsWhiteSpace(ch) || char.IsControl(ch) ? ' ' : ch;
            if (c == ' ' && lastSpace)
            {
                continue;
            }

            lastSpace = c == ' ';
            sb.Append(c == '"' ? '\'' : c);
        }

        var s = sb.ToString().Trim();
        return s.Length <= max ? s : string.Create(CultureInfo.InvariantCulture, $"{s[..max]}…(+{s.Length - max} chars)");
    }
}
