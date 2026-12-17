using Skywin.Actuation;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Perception;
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

    /// <summary>Creates a dispatcher.</summary>
    public ToolDispatcher(ScreenObserver observer, ActionExecutor executor, IActionLog log, IAgentHost host, AppMemory memory, DispatchOptions? options = null)
    {
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _options = options ?? new DispatchOptions();
    }

    /// <summary>Runs a call. Done is set when the call was <c>done</c>. Throws only on cancellation.</summary>
    public async Task<(ToolResult Result, (string Summary, bool Success)? Done)> DispatchAsync(ToolCall call, CancellationToken ct)
    {
        try
        {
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

                case ToolCatalog.ListWindows:
                    var windows = WindowList.Visible();
                    var list = string.Join('\n', windows.Take(30).Select(w => $"- {w.ProcessName}: \"{w.Title}\""));
                    return (new ToolResult(call.Id, windows.Count == 0 ? "no windows open" : list), null);

                case ToolCatalog.Wait:
                    return (await WaitAsync(call, args, ct).ConfigureAwait(false), null);

                case ToolCatalog.Annotate:
                    _host.Annotate(ResolveAnnotation(args));
                    return (new ToolResult(call.Id, "drawn"), null);

                case ToolCatalog.ClearAnnotations:
                    _host.ClearAnnotations();
                    return (new ToolResult(call.Id, "cleared"), null);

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

    private static ToolResult Error(ToolCall call, string message) => new(call.Id, message, IsError: true);
}
