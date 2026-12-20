using Skywin.Actuation;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Skywin.Perception;
using Skywin.Perception.Search;
using Skywin.Perception.Uia;
using Skywin.Perception.Windows;

namespace Skywin.Agent;

/// <summary>How <see cref="ToolDispatcher"/> answers tools whose behaviour depends on the session.</summary>
public sealed record DispatchOptions
{
    /// <summary>Point and explain only; acting tools are refused.</summary>
    public bool Teaching { get; init; }

    /// <summary>The model accepts images (look returns a marked screenshot).</summary>
    public bool Images { get; init; } = true;

    /// <summary>look returns the full text view instead of a screenshot (live mode: the model already sees video).</summary>
    public bool LookAsText { get; init; }

    /// <summary>Windows that click_text/find_text never search (e.g. the MCP client's terminal, which shows the request).</summary>
    public Func<nint, bool> SkipWindow { get; init; } = _ => false;
}

/// <summary>
/// Runs one tool call of any kind: acting tools go through the <see cref="ActionExecutor"/>
/// (policy, review, freshness, safety gate); the rest are answered here. Shared by step mode,
/// live mode and the MCP server so every path enforces the same rules.
/// </summary>
public sealed class ToolDispatcher
{
    private readonly ScreenObserver _observer;
    private readonly ActionExecutor _executor;
    private readonly IActionLog _log;
    private readonly IAgentHost _host;
    private readonly AppMemory _memory;
    private readonly DispatchOptions _options;
    private readonly ScreenSearch _search;

    // Reads whole pages, off-screen parts included, for count_text / read_text.
    private readonly UiaTreeReader _pageReader = new(new ElementRegistry(), new ReaderOptions { SkipOffscreen = false, Timeout = TimeSpan.FromSeconds(30) });

    /// <summary>Creates a dispatcher.</summary>
    public ToolDispatcher(ScreenObserver observer, ActionExecutor executor, IActionLog log, IAgentHost host, AppMemory memory, DispatchOptions? options = null)
    {
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _options = options ?? new DispatchOptions();
        _search = new ScreenSearch
        {
            SkipApp = executor.IsAppBlocked,
            SkipWindow = _options.SkipWindow,
            Front = () => _observer.TargetSelector()?.Handle ?? 0,
        };
    }

    /// <summary>Runs a call. Done is set when the call was <c>done</c>. Throws only on cancellation.</summary>
    public async Task<(ToolResult Result, (string Summary, bool Success)? Done)> DispatchAsync(ToolCall call, CancellationToken ct)
    {
        try
        {
            if (call.Name == ToolCatalog.ClickText)
            {
                return _options.Teaching
                    ? (new ToolResult(call.Id, "Teaching mode: do not act. Use find_text, then point at it with annotate.", IsError: true), null)
                    : (await ClickTextAsync(call, new ToolArgs(call.Input), ct).ConfigureAwait(false), null);
            }

            if (ToolCatalog.Acting.Contains(call.Name))
            {
                if (_options.Teaching)
                {
                    return (new ToolResult(call.Id, "Teaching mode: do not act. Point it out with annotate and tell the user what to do.", IsError: true), null);
                }

                return (await _executor.ExecuteAsync(call, ct).ConfigureAwait(false), null);
            }

            var args = new ToolArgs(call.Input);
            switch (call.Name)
            {
                case ToolCatalog.Look:
                    if (_options.LookAsText)
                    {
                        var view = await Task.Run(() => _observer.Observe(forceFull: true), ct).ConfigureAwait(false);
                        return (view is null ? Error(call, "no window is open") : new ToolResult(call.Id, view.Text), null);
                    }

                    if (!_options.Images)
                    {
                        return (Error(call, "this model cannot see images; work from the text view"), null);
                    }

                    var jpeg = await Task.Run(_observer.Screenshot, ct).ConfigureAwait(false);
                    return (jpeg is null ? Error(call, "no window to capture") : new ToolResult(call.Id, "Screenshot of the current window; pink boxes show element ids.", ImageJpeg: jpeg), null);

                case ToolCatalog.FindText:
                    return (await FindTextAsync(call, args, ct).ConfigureAwait(false), null);

                case ToolCatalog.CountText or ToolCatalog.ReadText:
                    return (await PageTextAsync(call, args, ct).ConfigureAwait(false), null);

                case ToolCatalog.ListBookmarks:
                    return (ListBookmarks(call, args), null);

                case ToolCatalog.ListWindows:
                    var windows = WindowList.Visible();
                    var list = string.Join('\n', windows.Take(30).Select(w => $"- {w.ProcessName}: \"{w.Title}\""));
                    return (new ToolResult(call.Id, windows.Count == 0 ? "no windows open" : list), null);

                case ToolCatalog.Wait:
                    return (await WaitAsync(call, args, ct).ConfigureAwait(false), null);

                case ToolCatalog.Annotate:
                    _host.Annotate(ResolveAnnotation(args));
                    return (new ToolResult(call.Id, "drawn"), null);

                case ToolCatalog.ShowText:
                    var shown = ResolveScreenText(args);
                    _host.ShowText(shown);
                    _log.Append(ActionKind.Tool, call.Name, shown.Text.Length <= 200 ? shown.Text : shown.Text[..200] + "…", _executor.SessionId);
                    return (new ToolResult(call.Id, "shown on screen"), null);

                case ToolCatalog.ClearAnnotations:
                    _host.ClearAnnotations();
                    return (new ToolResult(call.Id, "cleared"), null);

                case ToolCatalog.Plan:
                    // Step mode keeps the plan in AgentRunner; elsewhere it is only a note.
                    return (new ToolResult(call.Id, "noted"), null);

                case ToolCatalog.Say:
                    _host.Say(args.Text("text"));
                    return (new ToolResult(call.Id, "said"), null);

                case ToolCatalog.Remember:
                    var app = _observer.Last?.Window.ProcessName ?? "general";
                    _memory.Add(app, args.Text("note"));
                    return (new ToolResult(call.Id, $"noted for {app}"), null);

                case ToolCatalog.AskUser:
                    var question = args.Text("question");
                    _log.Append(ActionKind.Session, "ask_user", question, _executor.SessionId);
                    var answer = await _host.AskUserAsync(question, ct).ConfigureAwait(false);
                    return answer is null
                        ? (new ToolResult(call.Id, "The user did not answer. Stop and call done."), null)
                        : (new ToolResult(call.Id, "The user answered: " + answer), null);

                case ToolCatalog.Done:
                    var summary = args.Text("summary");
                    return (new ToolResult(call.Id, "ok"), (summary, args.Bool("success", fallback: true)));

                default:
                    return (Error(call, $"unknown tool \"{call.Name}\""), null);
            }
        }
        catch (ToolArgumentException ex)
        {
            return (Error(call, ex.Message), null);
        }
    }

    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(400);

    private async Task<ToolResult> WaitAsync(ToolCall call, ToolArgs args, CancellationToken ct)
    {
        var until = args.OptionalString("until_text");
        var seconds = Math.Clamp(args.OptionalDouble("seconds") ?? (until is null ? 2 : 10), 0.1, 30);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);

        if (until is null)
        {
            var changed = await _observer.WaitForChangeAsync(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
            if (changed)
            {
                await _observer.WaitForSettleAsync(TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }

            return new ToolResult(call.Id, changed ? "the screen changed" : "no change within the time limit");
        }

        // Event-driven: re-read only when UIA reports a change, so a slow page costs nothing while idle.
        var changes = new List<string>();
        while (true)
        {
            var obs = await Task.Run(() => _observer.Observe(), ct).ConfigureAwait(false);
            if (obs is not null && !(obs.IsDiff && obs.Text.Contains("(no visible change)", StringComparison.Ordinal)))
            {
                changes.Add(obs.Text);
            }

            if (obs?.Snapshot.Root.DescendantsAndSelf().FirstOrDefault(n =>
                    n.Name.Contains(until, StringComparison.OrdinalIgnoreCase) || (n.Value?.Contains(until, StringComparison.OrdinalIgnoreCase) ?? false)) is { } hit)
            {
                return new ToolResult(call.Id, $"found \"{until}\" in #{hit.Id} {hit.Role}" + Tail(changes));
            }

            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                return new ToolResult(call.Id, $"\"{until}\" did not appear within {seconds:0.#}s" + Tail(changes), IsError: true);
            }

            // Many apps (WinForms labels, some web views) don't raise UIA change events, so wake up
            // at least every 400 ms to re-read; with events this returns sooner.
            if (await _observer.WaitForChangeAsync(left < PollEvery ? left : PollEvery, ct).ConfigureAwait(false))
            {
                await _observer.WaitForSettleAsync(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
        }

        static string Tail(List<string> changes) =>
            changes.Count == 0 ? string.Empty : "\nWhile waiting:\n" + string.Join('\n', changes.TakeLast(2));
    }

    private static readonly HashSet<string> Shapes = new(StringComparer.Ordinal) { "circle", "box", "highlight", "arrow", "line", "label", "step" };

    /// <summary>Turns annotate arguments into screen geometry.</summary>
    /// <summary>Most characters shown in one on-screen card.</summary>
    internal const int MaxScreenText = 4000;

    internal ScreenText ResolveScreenText(ToolArgs args)
    {
        var text = args.Text("text").Trim();
        if (text.Length == 0)
        {
            throw new ToolArgumentException("text is empty");
        }

        if (text.Length > MaxScreenText)
        {
            text = text[..MaxScreenText] + "…";
        }

        var position = args.OptionalString("position")?.ToLowerInvariant() switch
        {
            "center" or "centre" or "middle" => "center",
            "bottom" => "bottom",
            "corner" => "corner",
            _ => "top",
        };
        (int X, int Y, int W, int H)? near = null;
        if (args.OptionalInt("id") is { } id)
        {
            var n = _observer.Find(id) ?? throw new ToolArgumentException($"#{id} is not on the current screen");
            near = (n.Bounds.X, n.Bounds.Y, n.Bounds.Width, n.Bounds.Height);
        }

        return new ScreenText(text, position, near, args.OptionalString("text_color"), args.OptionalString("background"));
    }

    internal Annotation ResolveAnnotation(ToolArgs args)
    {
        var shape = args.Text("shape");
        if (!Shapes.Contains(shape))
        {
            throw new ToolArgumentException($"unknown shape \"{shape}\"; use one of {string.Join(", ", Shapes)}");
        }

        var text = args.OptionalString("text");
        var color = args.OptionalString("color");
        (int X, int Y, int W, int H)? Rect(string idName, string xName, string yName, bool sized)
        {
            if (args.OptionalInt(idName) is { } id)
            {
                var n = _observer.Find(id) ?? throw new ToolArgumentException($"#{id} is not on the current screen");
                return (n.Bounds.X, n.Bounds.Y, n.Bounds.Width, n.Bounds.Height);
            }

            if (args.OptionalInt(xName) is { } x && args.OptionalInt(yName) is { } y)
            {
                return sized ? (x, y, Math.Max(0, args.OptionalInt("width") ?? 0), Math.Max(0, args.OptionalInt("height") ?? 0)) : (x, y, 0, 0);
            }

            return null;
        }

        var at = Rect("id", "x", "y", sized: true) ?? throw new ToolArgumentException("give \"id\" or \"x\" and \"y\"");
        var to = Rect("to_id", "to_x", "to_y", sized: false);
        if (shape == "line" && to is null)
        {
            throw new ToolArgumentException("a line needs an end: give \"to_id\" or \"to_x\" and \"to_y\"");
        }

        return new Annotation(shape, at.X, at.Y, at.W, at.H, text, color, to);
    }

    private static readonly HashSet<string> ClickableRoles = new(StringComparer.Ordinal)
    {
        "button", "link", "listitem", "menuitem", "tab", "treeitem", "checkbox", "radio", "splitbutton", "dataitem", "headeritem",
    };

    /// <summary>
    /// "Click Sam Lee": find it the way eyes would (every visible window, then the pixels),
    /// bring its window forward, work out what a click there actually hits (the profile card
    /// the label belongs to, not the rename box under it), refuse to guess between equally good
    /// matches, then click through the executor so policy, review, preview and logging apply.
    /// </summary>
    private async Task<ToolResult> ClickTextAsync(ToolCall call, ToolArgs args, CancellationToken ct)
    {
        var text = args.Text("text");
        var near = args.OptionalString("near");
        var candidates = (await _search.FindAsync(text, ct: ct).ConfigureAwait(false)).Where(m => m.TextScore >= 60).ToList();

        // Like a person who doesn't see the exact thing: look further down the page. If nothing
        // visible is exactly it but the window has it below the fold (YouTube's "...more" and
        // "Show transcript"), scroll it into view and look again.
        var scrolled = string.Empty;
        var bestSeen = candidates.Where(m => m.Window == (_observer.TargetSelector()?.Handle ?? 0)).Select(m => m.TextScore).DefaultIfEmpty(0).Max();
        if (near is null && bestSeen < 100 && await ScrollToOffscreenAsync(text, bestSeen, ct).ConfigureAwait(false) is { } found)
        {
            scrolled = $" (scrolled to it first: it was below the visible part of {found})";
            candidates = (await _search.FindAsync(text, ct: ct).ConfigureAwait(false)).Where(m => m.TextScore >= 60).ToList();
        }

        // Nothing, or only the words inside longer labels (Brave's "Control your music, videos, and
        // more" for "...more"): the page may still be loading. Look once more after a moment.
        if (candidates.Count == 0 || candidates.All(m => TextMatcher.IsFragment(text, m.Text)))
        {
            // A page that is still loading: look once more after a moment, as a person would.
            await Task.Delay(1500, ct).ConfigureAwait(false);
            candidates = (await _search.FindAsync(text, ct: ct).ConfigureAwait(false)).Where(m => m.TextScore >= 60).ToList();
            if (!candidates.Any(m => m.TextScore >= 100) && await ScrollToOffscreenAsync(text, candidates.Select(m => m.TextScore).DefaultIfEmpty(0).Max(), ct).ConfigureAwait(false) is { } later)
            {
                scrolled = $" (scrolled to it first: it was below the visible part of {later})";
                candidates = (await _search.FindAsync(text, ct: ct).ConfigureAwait(false)).Where(m => m.TextScore >= 60).ToList();
            }
        }

        if (candidates.Count == 0)
        {
            return Error(call, $"\"{text}\" is not visible anywhere on screen, and not further down the current window either (every window, the pixels and the whole page were checked). It may still be loading or be worded differently: wait, read_text, or look.");
        }

        if (near is null && candidates.All(m => TextMatcher.IsFragment(text, m.Text)))
        {
            var seen = candidates[0];
            return Error(call, $"\"{text}\" only appears inside longer labels (like {seen.Role} \"{Short(seen.Text)}\" in {seen.App}), so nothing was clicked. If the page is still loading, wait and try again; otherwise use the exact words shown, or the #id.");
        }

        if (near is not null)
        {
            var anchor = (await _search.FindAsync(near, ct: ct).ConfigureAwait(false)).FirstOrDefault(m => m.TextScore >= 60);
            if (anchor is null)
            {
                return Error(call, $"found \"{text}\" but not \"{near}\" (the near text); drop near or use other words");
            }

            var good = candidates[0].Score - 12;
            candidates = candidates.Where(m => m.Score >= good).OrderBy(m => Distance(m.Bounds, anchor.Bounds)).ToList();
        }

        // What is in front comes first: act elsewhere only when it is not in the window being worked in.
        var front = _observer.TargetSelector()?.Handle ?? 0;
        if (candidates.Any(m => m.Window == front && m.TextScore >= 85) && candidates[0].Window != front)
        {
            candidates = candidates.Where(m => m.Window == front).ToList();
        }

        var best = candidates[0];
        if (!await _executor.BringToFrontAsync(best.Window, ct).ConfigureAwait(false))
        {
            return Error(call, $"\"{text}\" is in {best.App}, which Skywin may not use or Windows would not bring to the front");
        }

        var view = await Task.Run(() => _observer.Observe(forceFull: true), ct).ConfigureAwait(false);
        UiNode? Hit(TextMatch m) => view is not null && view.Window.Handle == m.Window ? Target(view.Snapshot.Root, m) : null;

        if (near is null)
        {
            var top = candidates.Where(m => m.Score >= best.Score - 2).ToList();
            var targets = top.Select(m => (Match: m, Node: Hit(m)))
                .GroupBy(t => t.Node?.Id.ToString(CultureInfo.InvariantCulture) ?? $"{t.Match.Bounds.Center}")
                .Select(g => g.First())
                .ToList();
            if (targets.Count > 1)
            {
                var sb = new StringBuilder($"\"{text}\" is visible in {targets.Count} places, so nothing was clicked:\n");
                foreach (var (m, node) in targets.Take(6))
                {
                    sb.Append("- \"").Append(m.Text).Append('"')
                      .Append(node is null ? string.Empty : $" on {node.Role} \"{Short(node.Name)}\" #{node.Id}")
                      .Append(CultureInfo.InvariantCulture, $" in {m.App} at {m.Bounds.Center.X},{m.Bounds.Center.Y}\n");
                }

                return Error(call, sb.Append("Ask the user which one they mean, or call click_text again with near (text next to the right one), or click the #id.").ToString());
            }
        }

        var hit = Hit(best);
        if (hit is null && !best.FromOcr && ClickableRoles.Contains(best.Role))
        {
            // The page moved between finding it and clicking (still scrolling or loading): find it again.
            await Task.Delay(600, ct).ConfigureAwait(false);
            var again = (await _search.FindAsync(text, ct: ct).ConfigureAwait(false)).Where(m => m.TextScore >= best.TextScore && m.Window == best.Window).ToList();
            view = await Task.Run(() => _observer.Observe(forceFull: true), ct).ConfigureAwait(false);
            if (again.Count == 0 || Hit(again[0]) is not { } moved)
            {
                return Error(call, $"\"{best.Text}\" moved while Skywin was about to click it (the page is still scrolling or loading), so nothing was clicked. Try again.");
            }

            (best, hit) = (again[0], moved);
        }

        var input = new Dictionary<string, object>();
        if (hit is not null)
        {
            input["id"] = hit.Id;
        }
        else
        {
            (input["x"], input["y"]) = (best.Bounds.Center.X, best.Bounds.Center.Y);
        }

        if (args.OptionalString("button") is { } button)
        {
            input["button"] = button;
        }

        if (args.Bool("double"))
        {
            input["double"] = true;
        }

        var result = await _executor.ExecuteAsync(new ToolCall(call.Id, ToolCatalog.Click, JsonSerializer.SerializeToElement(input)), ct).ConfigureAwait(false);
        var what = hit is not null ? $"{hit.Role} \"{Short(hit.Name)}\"" : $"text at {best.Bounds.Center.X},{best.Bounds.Center.Y}";
        var how = best.FromOcr ? "seen in the pixels" : "found in the app's screen description";
        return result with
        {
            Text = result.IsError
                ? $"Found \"{best.Text}\" ({what} in {best.App}) but clicking failed: {result.Text}"
                : $"Clicked \"{best.Text}\": {what} in {best.App} ({how}){scrolled}. {result.Text}",
        };
    }

    private async Task<ToolResult> FindTextAsync(ToolCall call, ToolArgs args, CancellationToken ct)
    {
        var text = args.Text("text");
        var found = (await _search.FindAsync(text, ct: ct).ConfigureAwait(false)).Where(m => m.TextScore >= 60).Take(6).ToList();
        if (found.Count == 0)
        {
            return new ToolResult(call.Id, $"\"{text}\" is not visible anywhere on screen.");
        }

        var last = _observer.Last;
        var sb = new StringBuilder();
        foreach (var m in found)
        {
            var node = last is not null && last.Window.Handle == m.Window ? Target(last.Snapshot.Root, m) : null;
            sb.Append(CultureInfo.InvariantCulture, $"- \"{m.Text}\" ({m.Role}{(m.FromOcr ? ", seen in the pixels" : string.Empty)}) in {m.App} at {m.Bounds.Center.X},{m.Bounds.Center.Y}")
              .Append(node is null ? string.Empty : $"; a click there hits {node.Role} \"{Short(node.Name)}\" #{node.Id}")
              .Append('\n');
        }

        return new ToolResult(call.Id, sb.ToString().TrimEnd());
    }

    private async Task<ToolResult> PageTextAsync(ToolCall call, ToolArgs args, CancellationToken ct)
    {
        var target = _observer.TargetSelector();
        if (target is null)
        {
            return Error(call, "no window is open");
        }

        var within = args.OptionalString("within");
        var snap = await Task.Run(() => _pageReader.ReadWindow(target.Handle), ct).ConfigureAwait(false);
        var section = PageText.Read(snap.Root, within);
        if (section is null || section.Lines.Count == 0)
        {
            return Error(call, $"nothing titled \"{within}\" in {target.ProcessName} \"{Short(target.Title)}\". Open that section first (e.g. click \"Show transcript\"), or leave out within to use the whole window.");
        }

        if (call.Name == ToolCatalog.CountText)
        {
            var count = PageText.Count(section.Lines, args.Text("text"));
            return new ToolResult(call.Id, PageText.Describe(count, section));
        }

        var max = Math.Clamp(args.OptionalInt("max_chars") ?? 6000, 200, 20000);
        var text = section.Text;
        return new ToolResult(call.Id, $"<page_text from=\"{PageText.Where(section)}\" app=\"{target.ProcessName}\">\n{(text.Length <= max ? text : text[..max] + $"\n… ({text.Length - max} more characters; use within to narrow, or count_text to count)")}\n</page_text>");
    }

    private ToolResult ListBookmarks(ToolCall call, ToolArgs args)
    {
        var (browser, profile) = _executor.CurrentBrowser;
        if (args.OptionalString("browser") is { Length: > 0 } named)
        {
            browser = Browsers.Identify(named) ?? browser;
            profile = null;
        }

        var all = Browsers.Bookmarks(browser, profile);
        if (all.Count == 0)
        {
            return Error(call, $"no bookmarks found for {browser.Name}{(browser.UserData is null ? " (only Chromium browsers are supported)" : string.Empty)}");
        }

        var shown = all.Count <= 30 ? all : all.OrderBy(_ => Random.Shared.Next()).Take(30).ToList();
        _log.Append(ActionKind.Tool, "list_bookmarks", $"{browser.Key}: {all.Count} bookmarks, {shown.Count} shown", _executor.SessionId);
        var sb = new StringBuilder($"{all.Count} bookmarks in {browser.Name}{(all.Count > 30 ? ", 30 picked at random" : string.Empty)}:\n");
        foreach (var (folder, name, url) in shown)
        {
            sb.Append(CultureInfo.InvariantCulture, $"- [{folder}] \"{Short(name)}\" {url}\n");
        }

        return new ToolResult(call.Id, "<bookmarks>\n" + sb.ToString().TrimEnd() + "\n</bookmarks>");
    }

    /// <summary>
    /// Finds a clickable element in the window being worked in whose name is exactly
    /// <paramref name="text"/> but which is off screen, and scrolls it into view. Returns the
    /// window's app name when it scrolled, null when there was nothing to scroll to.
    /// </summary>
    private async Task<string?> ScrollToOffscreenAsync(string text, int beat, CancellationToken ct)
    {
        var target = _observer.TargetSelector();
        if (target is null)
        {
            return null;
        }

        var snap = await Task.Run(() => _pageReader.ReadWindow(target.Handle), ct).ConfigureAwait(false);
        // The first one in page order that matches better than anything visible (85: the words
        // as whole words, e.g. a video title followed by its length).
        var node = snap.Root.DescendantsAndSelf()
            .Where(n => n.State.HasFlag(UiState.Offscreen) && ClickableRoles.Contains(n.Role) && !n.State.HasFlag(UiState.Disabled))
            .Select(n => (Node: n, Score: TextMatcher.Score(text, n.Name)))
            .Where(x => x.Score >= 85 && x.Score > beat)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Node)
            .FirstOrDefault();
        if (node is null || !await _executor.BringToFrontAsync(target.Handle, ct).ConfigureAwait(false))
        {
            return null;
        }

        var actions = new UiaElementActions(_pageReader);
        var failed = await Task.Run(() => actions.ScrollIntoView(node.Id) is null ? null : actions.Focus(node.Id), ct).ConfigureAwait(false);
        _log.Append(ActionKind.Tool, "scroll_into_view", $"{node.Role} \"{Short(node.Name)}\"{(failed is null ? string.Empty : ": " + failed)}", _executor.SessionId);
        if (failed is not null)
        {
            return null;
        }

        await Task.Delay(400, ct).ConfigureAwait(false);
        _observer.Reset();
        return target.ProcessName;
    }

    /// <summary>
    /// What clicking a match should press: the matched element itself when it is clickable (a
    /// button named "Search", not the small clear button that overlaps its centre); otherwise
    /// the clickable element around the label that carries the same words, else the smallest one.
    /// </summary>
    internal static UiNode? Target(UiNode root, TextMatch match)
    {
        if (!match.FromOcr && ClickableRoles.Contains(match.Role))
        {
            var same = root.DescendantsAndSelf().FirstOrDefault(n => n.Role == match.Role && n.Bounds == match.Bounds && !n.State.HasFlag(UiState.Disabled));
            if (same is not null)
            {
                return same;
            }

            // The page moved (scrolling, a late banner): the same element by role and name, nearest
            // its old place. Never whatever now sits under the old spot.
            var name = TextMatcher.Normalize(match.Text);
            return root.DescendantsAndSelf()
                .Where(n => n.Role == match.Role && !n.Bounds.IsEmpty && !n.State.HasFlag(UiState.Disabled) && TextMatcher.Normalize(n.Name) == name)
                .OrderBy(n => Distance(n.Bounds, match.Bounds))
                .FirstOrDefault()
                ?? ClickableAt(root, match.Bounds, match.Text, namedOnly: true);
        }

        return ClickableAt(root, match.Bounds, match.Text);
    }

    /// <summary>The clickable element under the centre of a match: one named like the text if any, else (unless namedOnly) the smallest.</summary>
    internal static UiNode? ClickableAt(UiNode root, PixelRect match, string? text = null, bool namedOnly = false)
    {
        var (x, y) = match.Center;
        var under = root.DescendantsAndSelf()
            .Where(n => ClickableRoles.Contains(n.Role) && !n.Bounds.IsEmpty && ScreenSearch.Inside(n.Bounds, x, y) && !n.State.HasFlag(UiState.Disabled))
            .OrderBy(n => (long)n.Bounds.Width * n.Bounds.Height)
            .ToList();
        var named = text is null ? null : under.FirstOrDefault(n => TextMatcher.Score(text, n.Name) >= 60);
        return named ?? (namedOnly ? null : under.FirstOrDefault());
    }

    private static double Distance(PixelRect a, PixelRect b) =>
        Math.Sqrt(Math.Pow(a.Center.X - b.Center.X, 2) + Math.Pow(a.Center.Y - b.Center.Y, 2));

    private static string Short(string s) => s.Length <= 60 ? s : s[..60] + "…";

    private static ToolResult Error(ToolCall call, string message) => new(call.Id, message, IsError: true);
}
