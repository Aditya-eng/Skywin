using Skywin.Perception.Uia;
using Skywin.Perception.Windows;

namespace Skywin.Perception.Search;

/// <summary>Something on screen whose text matches a search.</summary>
/// <param name="Text">The text as shown.</param>
/// <param name="Role">Element role ("button", "link"...), or "text" for OCR.</param>
/// <param name="Bounds">Where it is, in physical screen pixels.</param>
/// <param name="Window">Top-level window it belongs to.</param>
/// <param name="App">Process name of that window.</param>
/// <param name="Score">Ranking: <paramref name="TextScore"/> plus bonuses (clickable, front window) minus penalties.</param>
/// <param name="TextScore">How well the text alone matches (<see cref="TextMatcher.Score"/>).</param>
/// <param name="FromOcr">Found in the pixels rather than in the accessibility tree.</param>
public sealed record TextMatch(string Text, string Role, PixelRect Bounds, nint Window, string App, int Score, int TextScore, bool FromOcr);

/// <summary>
/// Looks for text on screen the way a person scans it. Only what is actually visible counts
/// (a window hidden behind another is not seen). The front window is read first; other visible
/// windows next; the pixels through OCR when the apps don't describe the text. Ranking prefers
/// what a person would click: the card or button that carries the label over an edit box that
/// happens to contain it, or a small "More actions for ..." button next to it.
/// Never searches Skywin's own windows, or apps and windows the caller excludes.
/// </summary>
public sealed class ScreenSearch
{
    private static readonly HashSet<string> Clickable = new(StringComparer.Ordinal)
    {
        "button", "link", "listitem", "menuitem", "tab", "treeitem", "checkbox", "radio", "splitbutton", "dataitem", "headeritem",
    };

    // A separate reader: searching other windows must not replace the element ids of the window
    // the agent is working on.
    private readonly UiaTreeReader _reader = new(new ElementRegistry(), new ReaderOptions { Timeout = TimeSpan.FromSeconds(6) });

    /// <summary>Apps never searched (blocked apps, password managers).</summary>
    public Func<string, bool> SkipApp { get; init; } = _ => false;

    /// <summary>Windows never searched (e.g. the terminal an MCP client runs in, which shows the request).</summary>
    public Func<nint, bool> SkipWindow { get; init; } = _ => false;

    /// <summary>
    /// The window the user and agent are working in ("in front"). Default: the foreground window;
    /// the agent passes its target window, which skips Skywin's panel and an MCP client's terminal.
    /// </summary>
    public Func<nint> Front { get; init; } = UiaTreeReader.ForegroundWindow;

    /// <summary>Text score of a short query found only inside a longer label (<see cref="TextMatcher.IsFragment"/>).</summary>
    public const int FragmentScore = 65;

    /// <summary>How many windows, front to back, to search.</summary>
    public int MaxWindows { get; init; } = 8;

    /// <summary>
    /// Best matches first. Like eyes: the window in front is looked at properly, pixels included,
    /// before anything elsewhere counts. So the pixels are read whenever the front window's
    /// description has no good match (many pages draw labels the description leaves out).
    /// </summary>
    public async Task<IReadOnlyList<TextMatch>> FindAsync(string query, bool forceOcr = false, CancellationToken ct = default)
    {
        var front = Front();
        var found = await Task.Run(() => FindInUi(query), ct).ConfigureAwait(false);
        if (forceOcr || !found.Any(m => m.TextScore >= 85 && m.Window == front))
        {
            found = [.. found, .. await FindInPixelsAsync(query, ct).ConfigureAwait(false)];
        }

        return Rank(found);
    }

    /// <summary>Searches the accessibility trees of the visible windows, the front one first.</summary>
    public IReadOnlyList<TextMatch> FindInUi(string query)
    {
        var front = Front();
        var windows = WindowList.Visible().Take(MaxWindows).OrderBy(w => w.Handle == front ? 0 : 1).ToList();
        var matches = new List<TextMatch>();
        foreach (var w in windows)
        {
            if (Skipped(w.Handle, w.ProcessName))
            {
                continue;
            }

            UiSnapshot snapshot;
            try
            {
                snapshot = _reader.ReadWindow(w.Handle);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
            {
                continue; // closing or not answering: the pixel search still sees it
            }

            var windowArea = Math.Max(1L, (long)w.Bounds.Width * w.Bounds.Height);
            foreach (var n in snapshot.Root.DescendantsAndSelf().Skip(1)) // the window itself is its title, not a target
            {
                if (n.Bounds.IsEmpty || n.State.HasFlag(UiState.Password) || n.State.HasFlag(UiState.Offscreen))
                {
                    continue;
                }

                var byName = TextMatcher.Score(query, n.Name);
                var byValue = n.Value is { Length: > 0 } v ? TextMatcher.Score(query, v) : 0;
                var textScore = Math.Max(byName, byValue);
                if (textScore == 0 || !IsVisible(n.Bounds, w.Handle))
                {
                    continue;
                }

                var text = byName >= byValue ? n.Name : n.Value!;
                if (textScore < 100 && TextMatcher.IsFragment(query, text))
                {
                    textScore = Math.Min(textScore, FragmentScore); // a word inside a longer label: a weak match
                }

                var score = textScore;
                if (Clickable.Contains(n.Role))
                {
                    score += 8;
                }

                if (n.Role is "edit" or "combobox" || byValue > byName)
                {
                    score -= 25; // a field that contains the words: clicking it edits, it does not open
                }

                if (n.State.HasFlag(UiState.Disabled))
                {
                    score -= 20;
                }

                if ((long)n.Bounds.Width * n.Bounds.Height > windowArea / 4)
                {
                    score -= 15; // a whole page or panel that happens to carry the words
                }

                if (text.Length > Math.Max(48, query.Length * 3))
                {
                    score -= 10; // a paragraph that mentions it
                }

                if (w.Handle == front)
                {
                    score += 12;
                }

                matches.Add(new TextMatch(text, n.Role, n.Bounds, w.Handle, w.ProcessName, score, textScore, FromOcr: false));
            }

            // Found exactly in the window the user is looking at: no need to look further.
            if (w.Handle == front && matches.Any(m => m.TextScore == 100))
            {
                break;
            }
        }

        return matches;
    }

    /// <summary>Searches the pixels of the whole desktop with Windows OCR.</summary>
    public async Task<IReadOnlyList<TextMatch>> FindInPixelsAsync(string query, CancellationToken ct = default)
    {
        if (!ScreenOcr.Available)
        {
            return [];
        }

        var lines = await ScreenOcr.ReadAsync(ScreenOcr.VirtualScreen(), ct).ConfigureAwait(false);
        var words = TextMatcher.Normalize(query).Split(' ').Length;
        var front = Front();
        var matches = new List<TextMatch>();
        foreach (var line in lines)
        {
            // Best run of words in the line (a query of 2 words may be read as 1-4 OCR words).
            var best = (Score: 0, From: 0, Count: 0);
            for (var from = 0; from < line.Words.Count; from++)
            {
                for (var count = 1; count <= Math.Min(words + 2, line.Words.Count - from); count++)
                {
                    var s = TextMatcher.Score(query, string.Join(' ', line.Words.Skip(from).Take(count).Select(x => x.Text)));
                    if (s > best.Score)
                    {
                        best = (s, from, count);
                    }
                }
            }

            if (best.Score == 0)
            {
                continue;
            }

            var span = line.Words.Skip(best.From).Take(best.Count).ToList();
            var bounds = Union(span.Select(x => x.Bounds));
            var (cx, cy) = bounds.Center;
            var window = WindowList.RootAt(cx, cy);
            if (window == 0 || WindowList.IsOwn(window))
            {
                continue;
            }

            var app = WindowList.ProcessOf(window);
            if (Skipped(window, app))
            {
                continue;
            }

            var score = best.Score - 3 + (window == front ? 12 : 0) - (line.Text.Length > Math.Max(48, query.Length * 3) ? 10 : 0);
            matches.Add(new TextMatch(string.Join(' ', span.Select(x => x.Text)), "text", bounds, window, app, score, best.Score, FromOcr: true));
        }

        return matches;
    }

    /// <summary>
    /// Highest score first; among equals the smaller (more specific) element. A clickable element
    /// that contains a visible label matching the query gets a bonus (it is what the label belongs
    /// to: a profile card rather than the "More actions" button beside it). A match nested in a
    /// better one with the same text is dropped.
    /// </summary>
    public static IReadOnlyList<TextMatch> Rank(IEnumerable<TextMatch> matches)
    {
        var all = matches.ToList();
        var labels = all.Where(m => m.TextScore >= 85 && !Clickable.Contains(m.Role)).ToList();
        var boosted = all.Select(m => Clickable.Contains(m.Role) && labels.Any(l => l.Window == m.Window && !ReferenceEquals(l, m) && Inside(m.Bounds, l.Bounds.Center.X, l.Bounds.Center.Y))
            ? m with { Score = m.Score + 6 }
            : m);
        var ordered = boosted.OrderByDescending(m => m.Score).ThenBy(m => (long)m.Bounds.Width * m.Bounds.Height).ToList();
        var kept = new List<TextMatch>();
        foreach (var m in ordered)
        {
            if (!kept.Any(k => Overlaps(k.Bounds, m.Bounds) && TextMatcher.Normalize(k.Text) == TextMatcher.Normalize(m.Text)))
            {
                kept.Add(m);
            }
        }

        return kept;
    }

    /// <summary>True when the point is inside the rectangle.</summary>
    public static bool Inside(PixelRect r, int x, int y) => x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height;

    private bool Skipped(nint window, string app) =>
        SkipWindow(window) || SkipApp(app) || app.StartsWith("Skywin", StringComparison.OrdinalIgnoreCase);

    // Seen, not just present: the element's window is the one on top at its centre (or at a point
    // inside it, for elements partly covered). Skywin's own panel counts as see-through: it moves away.
    private static bool IsVisible(PixelRect r, nint window)
    {
        foreach (var (x, y) in new[] { r.Center, (r.X + 3, r.Y + 3), (r.X + r.Width - 4, r.Y + r.Height - 4) })
        {
            var top = WindowList.RootAt(x, y);
            if (top == window || (top != 0 && WindowList.IsOwn(top)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Overlaps(PixelRect a, PixelRect b) =>
        Inside(a, b.Center.X, b.Center.Y) || Inside(b, a.Center.X, a.Center.Y);

    private static PixelRect Union(IEnumerable<PixelRect> rects)
    {
        var list = rects.ToList();
        var left = list.Min(r => r.X);
        var top = list.Min(r => r.Y);
        var right = list.Max(r => r.X + r.Width);
        var bottom = list.Max(r => r.Y + r.Height);
        return new PixelRect(left, top, right - left, bottom - top);
    }
}
