using System.Text;
using System.Text.RegularExpressions;
using Skywin.Perception.Uia;

namespace Skywin.Perception.Search;

/// <summary>A section of a window's text: what it is called and its lines, top to bottom.</summary>
public sealed record TextSection(string Name, IReadOnlyList<string> Lines, bool WholeWindow = false)
{
    /// <summary>All lines as one text.</summary>
    public string Text => string.Join('\n', Lines);
}

/// <summary>How often a word occurs, with a few places it occurs.</summary>
public sealed record WordCount(string Word, int Exact, IReadOnlyDictionary<string, int> Longer, IReadOnlyList<string> Examples);

/// <summary>
/// Reads a window's whole text the way a person reads a page they scroll through: off-screen
/// parts included (a video transcript, a long article), each piece once. Can narrow it to one
/// section by its title ("Transcript", "Comments"), and counts words exactly, which a language
/// model can't do reliably over thousands of words.
/// </summary>
public static partial class PageText
{
    /// <summary>
    /// The text of the window, or of the section titled <paramref name="within"/>: the section is
    /// the nearest container around an element with that name that holds a good amount of text
    /// (the largest, when several match, e.g. a "Transcript" heading in the description and the
    /// transcript panel itself). Null when nothing has that name.
    /// </summary>
    public static TextSection? Read(UiNode root, string? within = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (string.IsNullOrWhiteSpace(within))
        {
            return new TextSection(root.Name, Lines(root), WholeWindow: true);
        }

        var parents = new Dictionary<UiNode, UiNode>(ReferenceEqualityComparer.Instance);
        foreach (var n in root.DescendantsAndSelf())
        {
            foreach (var c in n.Children)
            {
                parents[c] = n;
            }
        }

        var titles = root.DescendantsAndSelf()
            .Where(n => n != root && TextMatcher.Score(within, n.Name) >= 90 && n.Name.Length <= within.Length + 30)
            .ToList();
        TextSection? best = null;
        foreach (var title in titles)
        {
            // The section is the largest container the title still heads: climb while the title
            // stays among the container's first few lines. A heading buried in the middle of a
            // bigger container (a "Transcript" label inside a video description) stays small.
            var name = title.Name.Trim();
            var node = title;
            var lines = Lines(title);
            for (var up = 0; up < 8 && parents.TryGetValue(node, out var parent) && parent != root; up++)
            {
                if (!root.Bounds.IsEmpty && parent.Bounds.Width > root.Bounds.Width * 4 / 5)
                {
                    break; // that is the page itself, not a section of it
                }

                var wider = Lines(parent);
                var at = IndexOf(wider, name);
                if (at < 0 || at > 3)
                {
                    break;
                }

                node = parent;
                lines = wider;
            }

            // Browsers often flatten a page, so a panel's content is not inside any container
            // of its own but follows its title as siblings. Read it the way it looks: the
            // header row, then the blocks below that keep the same column.
            if (parents.TryGetValue(node, out var holder))
            {
                var run = ColumnAfter(holder.Children, node);
                if (run.Count > 0)
                {
                    var flat = Lines(node).Concat(run.SelectMany(Lines)).ToList();
                    if (flat.Count > lines.Count)
                    {
                        lines = flat;
                    }
                }
            }

            if (best is null || lines.Count > best.Lines.Count)
            {
                best = new TextSection(title.Name.Trim(), lines);
            }
        }

        return best;
    }

    /// <summary>
    /// The siblings after <paramref name="title"/> that belong to it on screen: first its header
    /// row (a close button, a search box, close below the title), then content blocks stacked in
    /// one column, as long as each keeps the first block's left edge and width.
    /// </summary>
    internal static IReadOnlyList<UiNode> ColumnAfter(IReadOnlyList<UiNode> siblings, UiNode title)
    {
        var start = -1;
        for (var i = 0; i < siblings.Count; i++)
        {
            if (ReferenceEquals(siblings[i], title))
            {
                start = i;
                break;
            }
        }

        var t = title.Bounds;
        if (start < 0 || t.IsEmpty)
        {
            return [];
        }

        var run = new List<UiNode>();
        var i2 = start + 1;
        var headerBottom = t.Y + (4 * t.Height);
        for (; i2 < siblings.Count; i2++)
        {
            var b = siblings[i2].Bounds;
            if (b.IsEmpty || b.Y < t.Y - t.Height || b.Y > headerBottom || b.Height > 3 * t.Height)
            {
                break;
            }

            run.Add(siblings[i2]);
        }

        PixelRect? column = null;
        for (; i2 < siblings.Count; i2++)
        {
            var b = siblings[i2].Bounds;
            if (b.IsEmpty)
            {
                continue;
            }

            column ??= b;
            if (Math.Abs(b.X - column.Value.X) > 12 || Math.Abs(b.Width - column.Value.Width) > column.Value.Width / 20)
            {
                break;
            }

            run.Add(siblings[i2]);
        }

        return column is null ? [] : run;
    }

    private static int IndexOf(IReadOnlyList<string> lines, string text)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (string.Equals(lines[i], text, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Each distinct piece of text once, top to bottom. A child whose text is already part of its
    /// parent's (a transcript line's label and its text node) is not repeated.
    /// </summary>
    public static IReadOnlyList<string> Lines(UiNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var lines = new List<string>();
        Walk(root, null);
        return lines;

        void Walk(UiNode n, string? parentText)
        {
            if (n.State.HasFlag(UiState.Password))
            {
                return;
            }

            // Input boxes are not the page's content: what is typed in a search box ("tech") must
            // not count as an occurrence on the page.
            var own = n.Name.Trim();
            var shown = own.Length > 0 && (parentText is null || !parentText.Contains(own, StringComparison.Ordinal))
                && n.Role is not ("window" or "pane" or "image" or "edit" or "combobox");
            if (shown)
            {
                lines.Add(own.ReplaceLineEndings(" "));
            }

            foreach (var c in n.Children)
            {
                Walk(c, shown ? own : parentText);
            }
        }
    }

    /// <summary>
    /// What a person glimpses just below the visible part of a page: the text of items in the
    /// next screen and a half below <paramref name="view"/>, in page order, each once, without
    /// bare numbers and repeated labels. Video titles and their dates often sit there while only
    /// the thumbnails are on screen.
    /// </summary>
    public static IReadOnlyList<string> BelowFold(UiNode root, PixelRect view, int max = 24)
    {
        ArgumentNullException.ThrowIfNull(root);
        var bottom = view.Y + view.Height;
        var limit = bottom + (view.Height * 3 / 2);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<string>();
        Walk(root, null);
        return lines;

        void Walk(UiNode n, string? parentText)
        {
            if (lines.Count >= max || n.State.HasFlag(UiState.Password))
            {
                return;
            }

            var own = n.Name.Trim().ReplaceLineEndings(" ");
            var b = n.Bounds;
            var rail = view.Width * 15 / 100; // side menus: the eyes stay on the main column
            var below = !b.IsEmpty && b.Y >= bottom && b.Y < limit && b.X < view.X + view.Width && b.X + b.Width > view.X
                && b.X + b.Width > view.X + rail && b.X < view.X + view.Width - rail;
            var shown = below && own.Length >= 3 && n.Role is not ("window" or "pane" or "image" or "document")
                && (parentText is null || !parentText.Contains(own, StringComparison.Ordinal))
                && !BareNumber().IsMatch(own) && seen.Add(own);
            if (shown)
            {
                lines.Add(own.Length <= 120 ? own : own[..120] + "…");
            }

            foreach (var c in n.Children)
            {
                Walk(c, shown ? own : parentText);
            }
        }
    }

    [GeneratedRegex(@"^[\d.,:]+\s*[kmb]?$", RegexOptions.IgnoreCase)]
    private static partial Regex BareNumber();

    /// <summary>
    /// Counts <paramref name="word"/> as a whole word (case-insensitive; "tech-savvy" and
    /// "tech's" count, "technology" doesn't), and separately lists longer words that start with it.
    /// </summary>
    public static WordCount Count(IReadOnlyList<string> lines, string word)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(word);
        var w = word.Trim();
        var exact = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(w) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var longer = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(w) + @"[\p{L}\p{N}]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var count = 0;
        var others = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var examples = new List<string>();
        foreach (var line in lines)
        {
            var hits = exact.Count(line);
            if (hits > 0)
            {
                count += hits;
                if (examples.Count < 5)
                {
                    examples.Add(line.Length <= 140 ? line : line[..140] + "…");
                }
            }

            foreach (Match m in longer.Matches(line))
            {
                others[m.Value.ToLowerInvariant()] = others.GetValueOrDefault(m.Value.ToLowerInvariant()) + 1;
            }
        }

        return new WordCount(w, count, others, examples);
    }

    /// <summary>A short, readable report of a count.</summary>
    public static string Describe(WordCount c, TextSection section)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(section);
        var sb = new StringBuilder();
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"\"{c.Word}\" appears {c.Exact} time{(c.Exact == 1 ? string.Empty : "s")} as a whole word in {Where(section)} ({section.Lines.Count} lines read, off-screen parts included).");
        if (c.Longer.Count > 0)
        {
            sb.Append(" Not counted, longer words starting with it: ")
              .Append(string.Join(", ", c.Longer.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key} ×{kv.Value}"))).Append('.');
        }

        if (c.Examples.Count > 0)
        {
            sb.Append("\nFor example:\n").Append(string.Join('\n', c.Examples.Select(e => "- " + e)));
        }

        return sb.ToString();
    }

    /// <summary>"the section "Transcript"" or "the whole window".</summary>
    public static string Where(TextSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return section.WholeWindow ? "the whole window" : $"the section \"{section.Name}\"";
    }
}
