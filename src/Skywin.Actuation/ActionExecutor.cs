using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Perception;
using Skywin.Perception.Uia;
using Skywin.Perception.Windows;

namespace Skywin.Actuation;

/// <summary>Where an action is about to land, for the overlay to highlight.</summary>
public sealed record ActionPreview(string Tool, PixelRect Target, string Label);

/// <summary>The target changed since the model looked; the action was not performed.</summary>
public sealed class StaleTargetException(string message) : Exception(message);

/// <summary>Settings for <see cref="ActionExecutor"/>.</summary>
public sealed record ExecutorOptions
{
    /// <summary>Wait this long without UI changes before reporting an action done.</summary>
    public TimeSpan SettleQuiet { get; init; } = TimeSpan.FromMilliseconds(120);

    /// <summary>Never wait longer than this for the UI to settle.</summary>
    public TimeSpan SettleMax { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>How long a preview highlight shows before the action runs (0 = none).</summary>
    public TimeSpan PreviewDelay { get; init; } = TimeSpan.Zero;

    /// <summary>Extra pause after each action, so the user can follow along (deliberate speed).</summary>
    public TimeSpan AfterActionDelay { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// Re-check the target right before acting: an element that moved is followed to its new
    /// place, one that is gone is refused, and a point whose pixels changed since the model's
    /// last image is refused.
    /// </summary>
    public bool CheckFreshness { get; init; } = true;

    /// <summary>Points the agent must never click (default: anything on Skywin's own windows).</summary>
    public Func<int, int, bool> IsBlockedPoint { get; init; } = (x, y) => WindowList.IsOwn(WindowList.RootAt(x, y));
}

/// <summary>
/// Runs acting tools. Order for every call: validate arguments, resolve the target, risk policy
/// (block or ask the user), safety checkpoint, preview, act, wait for the UI to settle.
/// </summary>
public sealed class ActionExecutor
{
    private readonly ScreenObserver _observer;
    private readonly ISafetyGate _gate;
    private readonly IRiskPolicy _policy;
    private readonly IActionLog _log;
    private readonly ExecutorOptions _options;
    private readonly InputInjector _input = new();

    /// <summary>Creates an executor.</summary>
    public ActionExecutor(ScreenObserver observer, ISafetyGate gate, IRiskPolicy policy, IActionLog log, ExecutorOptions? options = null)
    {
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _options = options ?? new ExecutorOptions();
    }

    /// <summary>Raised just before an action runs (or would run, in dry-run mode).</summary>
    public event Action<ActionPreview>? Previewing;

    /// <summary>When true, actions are previewed and logged but never performed.</summary>
    public bool DryRun { get; set; }

    /// <summary>Session id stamped on log entries.</summary>
    public string? SessionId { get; set; }

    /// <summary>
    /// The browser the user named ("open Chrome..."). launch starts it even when the model asks
    /// for another browser, and web addresses open in it instead of the default browser.
    /// </summary>
    public Browser? PreferredBrowser { get; set; }

    // The browser (and profile folder) last started this session: web addresses open there.
    private (Browser Browser, string? ProfileDir, bool Private)? _lastBrowser;

    /// <summary>True when the user asked for a private / incognito window: browsers then open in one.</summary>
    public bool PreferPrivate { get; set; }

    /// <summary>The browser and profile this session works in: the last one started, else the one the user named, else the default.</summary>
    public (Browser Browser, string? ProfileDir) CurrentBrowser =>
        _lastBrowser is { } l ? (l.Browser, l.ProfileDir) : (PreferredBrowser ?? Browsers.Default() ?? Browsers.Known[0], null);

    /// <summary>True when the risk policy blocks the app outright (never searched, focused or acted on).</summary>
    public bool IsAppBlocked(string app) =>
        _policy.Assess(new ActionContext(ToolCatalog.FocusWindow, default, app, string.Empty, null, null, false)).Level == RiskLevel.Blocked;

    /// <summary>
    /// Brings a window forward for a following action (click_text on something in another window).
    /// Waits out a pause, refuses blocked apps, logs it. False when Windows refused.
    /// </summary>
    public async Task<bool> BringToFrontAsync(nint hwnd, CancellationToken ct)
    {
        await _gate.CheckpointAsync(ct).ConfigureAwait(false);
        var app = WindowList.ProcessOf(hwnd);
        if (IsAppBlocked(app))
        {
            return false;
        }

        if (InputInjector.ForegroundRoot() == hwnd)
        {
            return true;
        }

        _log.Append(ActionKind.Tool, ToolCatalog.FocusWindow, $"bring {app} to the front", SessionId);
        return DryRun || await WindowControl.FocusAsync(hwnd, ct).ConfigureAwait(false);
    }

    /// <summary>Cursor travel style.</summary>
    public MouseSpeed MouseSpeed
    {
        get => _input.Speed;
        set => _input.Speed = value;
    }

    /// <summary>
    /// Runs one acting tool call and describes the outcome for the model. Throws only
    /// <see cref="OperationCanceledException"/> (the session stopped); every other failure becomes an error result.
    /// </summary>
    public async Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!ToolCatalog.Acting.Contains(call.Name))
        {
            return new ToolResult(call.Id, $"\"{call.Name}\" is not an action tool", IsError: true);
        }

        try
        {
            var plan = await Task.Run(() => Plan(call.Name, new ToolArgs(call.Input), call), ct).ConfigureAwait(false);

            var risk = _policy.Assess(plan.Context);
            if (risk.Level == RiskLevel.Blocked)
            {
                _log.Append(ActionKind.Safety, "blocked", $"{plan.Summary}: {risk.Reason}", SessionId);
                return new ToolResult(call.Id, $"Blocked by Skywin's safety policy: {risk.Reason}. Do not try to work around this; tell the user.", IsError: true);
            }

            if (risk.Level == RiskLevel.NeedsReview)
            {
                _log.Append(ActionKind.Safety, "review", $"{plan.Summary}: {risk.Reason}", SessionId);
                var target = plan.Highlight.IsEmpty ? ((int, int, int, int)?)null : (plan.Highlight.X, plan.Highlight.Y, plan.Highlight.Width, plan.Highlight.Height);
                var approved = await _gate.ReviewAsync(new ReviewRequest(plan.Summary, risk.Reason, plan.Context.App, target), ct).ConfigureAwait(false);
                _log.Append(ActionKind.User, approved ? "approved" : "declined", plan.Summary, SessionId);
                if (!approved)
                {
                    return new ToolResult(call.Id, "The user declined this action. Do not retry it; ask what they want instead.", IsError: true);
                }
            }

            await _gate.CheckpointAsync(ct).ConfigureAwait(false);

            Previewing?.Invoke(new ActionPreview(call.Name, plan.Highlight, plan.Summary));
            if (DryRun)
            {
                _log.Append(ActionKind.Tool, call.Name, "dry run: " + plan.Summary, SessionId);
                return new ToolResult(call.Id, $"Dry run: would {plan.Summary}. Nothing was changed.");
            }

            if (_options.PreviewDelay > TimeSpan.Zero)
            {
                await Task.Delay(_options.PreviewDelay, ct).ConfigureAwait(false);
                await _gate.CheckpointAsync(ct).ConfigureAwait(false);
            }

            var outcome = await plan.Run(ct).ConfigureAwait(false);
            _log.Append(ActionKind.Tool, call.Name, plan.LogDetail, SessionId);
            await _observer.WaitForSettleAsync(_options.SettleQuiet, _options.SettleMax, ct).ConfigureAwait(false);
            if (_options.AfterActionDelay > TimeSpan.Zero)
            {
                await Task.Delay(_options.AfterActionDelay, ct).ConfigureAwait(false);
            }

            return new ToolResult(call.Id, outcome);
        }
        catch (StaleTargetException ex)
        {
            _log.Append(ActionKind.Safety, "stale", $"{call.Name}: {ex.Message}", SessionId);
            return new ToolResult(call.Id, $"Not done: {ex.Message}. Look at the current screen and try again.", IsError: true);
        }
        catch (Exception ex) when (ex is ToolArgumentException or FormatException or InvalidOperationException or COMException or Win32Exception or ArgumentException)
        {
            _log.Append(ActionKind.Tool, call.Name, "failed: " + ex.Message, SessionId);
            return new ToolResult(call.Id, ex.Message, IsError: true);
        }
    }

    private sealed record ActionPlan(ActionContext Context, string Summary, string LogDetail, PixelRect Highlight, Func<CancellationToken, Task<string>> Run);

    private ActionPlan Plan(string tool, ToolArgs args, ToolCall call)
    {
        var obs = _observer.Last;
        var window = obs?.Window;
        var app = window?.ProcessName ?? "unknown";
        var title = window?.Title ?? string.Empty;

        UiNode? NodeArg(string name)
        {
            if (args.OptionalInt(name) is not { } id)
            {
                return null;
            }

            return _observer.Find(id) ?? throw new ToolArgumentException($"#{id} is not on the current screen; look again");
        }

        (int X, int Y, PixelRect Rect) PointArg(string idName, string xName, string yName, bool required = true)
        {
            if (NodeArg(idName) is { } node)
            {
                if (node.Bounds.IsEmpty)
                {
                    throw new ToolArgumentException($"#{node.Id} has no position on screen; try invoke or scroll it into view");
                }

                var (cx, cy) = node.Bounds.Center;
                return (cx, cy, node.Bounds);
            }

            if (args.OptionalInt(xName) is { } x && args.OptionalInt(yName) is { } y)
            {
                return (x, y, new PixelRect(x - 12, y - 12, 24, 24));
            }

            if (!required && window is not null)
            {
                var (cx, cy) = window.Bounds.Center;
                return (cx, cy, window.Bounds);
            }

            throw new ToolArgumentException($"give \"{idName}\" or both \"{xName}\" and \"{yName}\"");
        }

        // Re-resolves a target just before input goes out (see ExecutorOptions.CheckFreshness).
        // Returns the point to use and a note for the model when the element had moved.
        (int X, int Y, string Note) Fresh(UiNode? node, int x, int y)
        {
            if (!_options.CheckFreshness)
            {
                return (x, y, string.Empty);
            }

            if (node is not null)
            {
                var now = _observer.CurrentBounds(node.Id)
                    ?? throw new StaleTargetException($"#{node.Id} {node.Role}{(node.Name.Length > 0 ? $" \"{Short(node.Name)}\"" : string.Empty)} is no longer on screen");
                if (now == node.Bounds)
                {
                    return (x, y, string.Empty);
                }

                var (nx, ny) = now.Center;
                return (nx, ny, string.Create(CultureInfo.InvariantCulture, $" (#{node.Id} had moved; used its new position {nx},{ny})"));
            }

            if (_observer.CheckPixelsFresh(x, y) is { } reason)
            {
                throw new StaleTargetException(reason);
            }

            return (x, y, string.Empty);
        }

        void EnsureNotOwn(int x, int y)
        {
            if (_options.IsBlockedPoint(x, y))
            {
                throw new InvalidOperationException("that point is covered by the Skywin panel; use invoke/select, or scroll the target elsewhere");
            }
        }

        ActionContext Ctx(UiNode? target, string? appOverride = null) =>
            new(tool, call.Input, appOverride ?? app, title, target?.Role, target?.Name, target is not null && target.State.HasFlag(UiState.Password));

        string Describe(UiNode? n) => n is null ? string.Empty : $" #{n.Id} {n.Role}{(n.Name.Length > 0 ? $" \"{Short(n.Name)}\"" : string.Empty)}";

        switch (tool)
        {
            case ToolCatalog.Click:
            {
                var node = NodeArg("id");
                var (x, y, rect) = PointArg("id", "x", "y");
                var button = args.OptionalString("button") ?? "left";
                var dbl = args.Bool("double");
                var summary = $"{(dbl ? "double-" : string.Empty)}{(button == "left" ? string.Empty : button + "-")}click{Describe(node)} at {x},{y} in {app}";
                return new ActionPlan(Ctx(node), summary, summary, rect, async ct =>
                {
                    var (fx, fy, note) = Fresh(node, x, y);
                    EnsureNotOwn(fx, fy);
                    await EnsureInputReachesAsync(ct).ConfigureAwait(false);
                    await _input.ClickAsync(fx, fy, button, dbl, ct).ConfigureAwait(false);
                    return "clicked" + note;
                });
            }

            case ToolCatalog.TypeText:
            {
                var text = args.Text("text");
                var node = NodeArg("id");
                var submit = args.Bool("submit");
                var isPassword = node?.State.HasFlag(UiState.Password) == true;
                var shown = isPassword ? "(hidden)" : $"\"{Short(text, 60)}\"";
                var summary = $"type {shown}{(node is null ? string.Empty : " into" + Describe(node))}{(submit ? " and press Enter" : string.Empty)} in {app}";
                var logDetail = $"{text.Length} chars{(node is null ? string.Empty : " into" + Describe(node))}{(submit ? " + Enter" : string.Empty)}";
                return new ActionPlan(Ctx(node), summary, logDetail, node?.Bounds ?? window?.Bounds ?? default, async ct =>
                {
                    var hwnd = await FocusTargetAsync(ct).ConfigureAwait(false);
                    if (node is not null && _observer.Actions.Focus(node.Id) is not null)
                    {
                        // No UIA focus support: click into the element instead.
                        var (cx, cy) = node.Bounds.Center;
                        var (x, y, _) = Fresh(node, cx, cy);
                        EnsureNotOwn(x, y);
                        await _input.ClickAsync(x, y, "left", false, ct).ConfigureAwait(false);
                    }

                    await InputInjector.TypeTextAsync(text, hwnd, ct).ConfigureAwait(false);
                    if (submit)
                    {
                        InputInjector.PressChord([0x0D]);
                    }

                    return $"typed {text.Length} characters{(submit ? " and pressed Enter" : string.Empty)}";
                });
            }

            case ToolCatalog.PressKeys:
            {
                var chord = args.Text("keys");
                var keys = KeyNames.Parse(chord);
                var repeat = Math.Clamp(args.OptionalInt("repeat") ?? 1, 1, 20);
                var summary = $"press {chord}{(repeat > 1 ? $" x{repeat}" : string.Empty)} in {app}";
                return new ActionPlan(Ctx(null), summary, summary, window?.Bounds ?? default, async ct =>
                {
                    await FocusTargetAsync(ct).ConfigureAwait(false);
                    for (var i = 0; i < repeat; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        InputInjector.PressChord(keys);
                        if (repeat > 1)
                        {
                            await Task.Delay(30, ct).ConfigureAwait(false);
                        }
                    }

                    return "pressed " + chord;
                });
            }

            case ToolCatalog.Scroll:
            {
                var node = NodeArg("id");
                var (x, y, rect) = PointArg("id", "x", "y", required: false);
                var dir = args.Text("direction");
                var amount = Math.Clamp(args.OptionalInt("amount") ?? 3, 1, 30);
                var (down, right) = dir switch
                {
                    "up" => (-amount, 0),
                    "down" => (amount, 0),
                    "left" => (0, -amount),
                    "right" => (0, amount),
                    _ => throw new ToolArgumentException("direction must be up, down, left or right"),
                };
                var summary = $"scroll {dir} {amount}{Describe(node)} in {app}";
                return new ActionPlan(Ctx(node), summary, summary, rect, async ct =>
                {
                    // Scrolling over a window's middle (no target given) needs no pixel check.
                    var (fx, fy, note) = node is null && !args.Has("x") ? (x, y, string.Empty) : Fresh(node, x, y);
                    EnsureNotOwn(fx, fy);
                    await EnsureInputReachesAsync(ct).ConfigureAwait(false);
                    await _input.ScrollAsync(fx, fy, down, right, ct).ConfigureAwait(false);
                    return $"scrolled {dir}{note}";
                });
            }

            case ToolCatalog.Drag:
            {
                var (x1, y1, r1) = PointArg("from_id", "from_x", "from_y");
                var (x2, y2, _) = PointArg("to_id", "to_x", "to_y");
                var summary = $"drag from {x1},{y1} to {x2},{y2} in {app}";
                var fromNode = NodeArg("from_id");
                var toNode = NodeArg("to_id");
                return new ActionPlan(Ctx(fromNode), summary, summary, r1, async ct =>
                {
                    var (fx1, fy1, n1) = Fresh(fromNode, x1, y1);
                    var (fx2, fy2, n2) = Fresh(toNode, x2, y2);
                    EnsureNotOwn(fx1, fy1);
                    EnsureNotOwn(fx2, fy2);
                    await EnsureInputReachesAsync(ct).ConfigureAwait(false);
                    await _input.DragAsync(fx1, fy1, fx2, fy2, ct).ConfigureAwait(false);
                    return "dragged" + n1 + n2;
                });
            }

            case ToolCatalog.Invoke or ToolCatalog.Toggle or ToolCatalog.Select or ToolCatalog.Expand or ToolCatalog.Collapse:
            {
                var node = NodeArg("id") ?? throw new ToolArgumentException("missing \"id\"");
                var summary = $"{tool}{Describe(node)} in {app}";
                return new ActionPlan(Ctx(node), summary, summary, node.Bounds, _ => Task.FromResult(Done(tool switch
                {
                    ToolCatalog.Invoke => _observer.Actions.Invoke(node.Id),
                    ToolCatalog.Toggle => _observer.Actions.Toggle(node.Id),
                    ToolCatalog.Select => _observer.Actions.Select(node.Id),
                    ToolCatalog.Expand => _observer.Actions.Expand(node.Id),
                    _ => _observer.Actions.Collapse(node.Id),
                }, tool + "d")));
            }

            case ToolCatalog.SetValue:
            {
                var node = NodeArg("id") ?? throw new ToolArgumentException("missing \"id\"");
                var text = args.Text("text");
                var isPassword = node.State.HasFlag(UiState.Password);
                var summary = $"set{Describe(node)} to {(isPassword ? "(hidden)" : $"\"{Short(text, 60)}\"")} in {app}";
                return new ActionPlan(Ctx(node), summary, $"set{Describe(node)} ({text.Length} chars)", node.Bounds,
                    _ => Task.FromResult(Done(_observer.Actions.SetValue(node.Id, text), "value set")));
            }

            case ToolCatalog.FocusWindow:
            {
                var query = args.Text("query");
                var target = WindowControl.Find(query) ?? throw new InvalidOperationException($"no open window matches \"{query}\"; try list_windows or launch");
                var summary = $"bring \"{Short(target.Title)}\" ({target.ProcessName}) to the front";
                return new ActionPlan(Ctx(null, target.ProcessName), summary, summary, target.Bounds, async ct =>
                    await WindowControl.FocusAsync(target.Handle, ct).ConfigureAwait(false)
                        ? $"\"{target.Title}\" is now in front"
                        : throw new InvalidOperationException("Windows refused to switch windows; try clicking the window"));
            }

            case ToolCatalog.CloseWindow:
            {
                var query = args.OptionalString("query");
                var target = query is null ? window : WindowControl.Find(query);
                if (target is null)
                {
                    throw new InvalidOperationException(query is null ? "no window to close" : $"no open window matches \"{query}\"");
                }

                var summary = $"close \"{Short(target.Title)}\" ({target.ProcessName})";
                return new ActionPlan(Ctx(null, target.ProcessName), summary, summary, target.Bounds, _ =>
                {
                    WindowControl.Close(target.Handle);
                    return Task.FromResult("asked the window to close");
                });
            }

            case ToolCatalog.Launch or ToolCatalog.Open:
            {
                var isLaunch = tool == ToolCatalog.Launch;
                var target = args.Text(isLaunch ? "app" : "target");
                var profileArg = isLaunch ? args.OptionalString("profile") : null;
                var urlArg = isLaunch ? args.OptionalString("url") : null;
                var privateArg = isLaunch && args.Bool("private");
                var (file, arguments, note, browser, profileDir, inPrivate) = ResolveLaunch(isLaunch, target,
                    string.IsNullOrWhiteSpace(profileArg) ? null : profileArg.Trim(),
                    string.IsNullOrWhiteSpace(urlArg) ? null : urlArg.Trim(),
                    privateArg || PreferPrivate);
                var shown = browser is null ? target : browser.Key + (arguments.Length > 0 ? " " + arguments : string.Empty);
                var summary = $"{(isLaunch ? "start" : "open")} {Short(shown, 100)}";
                return new ActionPlan(Ctx(null, browser?.Key ?? target), summary, summary + note, default, async ct =>
                {
                    if (browser is not null && isLaunch)
                    {
                        _lastBrowser = (browser, profileDir, inPrivate);
                    }

                    var w = await WindowControl.ShellOpenAsync(file, arguments, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
                    if (w is not null)
                    {
                        await WindowControl.FocusAsync(w.Handle, ct).ConfigureAwait(false);
                        if (browser is not null && arguments.Contains("://", StringComparison.Ordinal))
                        {
                            w = w with { Title = await WindowControl.WaitForPageTitleAsync(w.Handle, w.Title, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false) };
                        }

                        _observer.Reset();
                        return $"opened{note}; new window \"{w.Title}\" ({w.ProcessName})";
                    }

                    return $"started{note}; no new window appeared yet (it may reuse an existing window or still be loading)";
                });
            }

            default:
                throw new ToolArgumentException($"unknown tool \"{tool}\"");
        }
    }

    /// <summary>
    /// Works out what launch/open really start. A browser the user named wins over the model's
    /// choice; web addresses go to that browser (or the one started earlier in this session,
    /// in the same profile) instead of the default browser; profile picks a browser profile by
    /// its name, account name or email, so the profile picker never appears.
    /// </summary>
    private (string File, string Arguments, string Note, Browser? Browser, string? ProfileDir, bool Private) ResolveLaunch(bool isLaunch, string target, string? profileQuery, string? launchUrl, bool wantPrivate)
    {
        var (file, arguments) = WindowControl.SplitCommand(target);
        Browser? browser;
        var note = string.Empty;
        string? url = null;
        if (isLaunch)
        {
            browser = Browsers.Identify(target);
            if (browser is null && PreferredBrowser is not null && (launchUrl is not null || IsWebAddress(target)))
            {
                browser = PreferredBrowser; // "launch youtube.com" after the user named a browser
                launchUrl ??= target;
            }

            if (browser is null)
            {
                return profileQuery is null && launchUrl is null
                    ? (file, arguments, string.Empty, null, null, false)
                    : throw new ToolArgumentException("profile and url only work when launching a browser (chrome, msedge, brave, vivaldi, firefox)");
            }

            if (PreferredBrowser is { } wanted && wanted.Key != browser.Key)
            {
                note = $" (the user asked for {wanted.Name}, so {wanted.Name} was started instead of {browser.Name})";
                browser = wanted;
            }
        }
        else
        {
            if (!IsWebAddress(target))
            {
                return (file, arguments, string.Empty, null, null, false);
            }

            browser = PreferredBrowser ?? _lastBrowser?.Browser;
            wantPrivate |= _lastBrowser is { Private: true } lb && lb.Browser.Key == browser?.Key;
            if (browser is null && !wantPrivate)
            {
                return (WebUrl(target), string.Empty, string.Empty, null, null, false); // the user's default browser
            }

            browser ??= Browsers.Default() ?? Browsers.Known[0];
            url = WebUrl(target);
            arguments = string.Empty;
            note = $" in {browser.Name}";
        }

        if (launchUrl is not null)
        {
            if (!IsWebAddress(launchUrl))
            {
                throw new ToolArgumentException($"url must be a web address, not \"{launchUrl}\"");
            }

            url = WebUrl(launchUrl);
            arguments = string.Empty;
        }

        string? dir = null;
        if (profileQuery is not null)
        {
            var profiles = Browsers.Profiles(browser);
            var found = Browsers.MatchProfile(profiles, profileQuery);
            dir = found.Count switch
            {
                1 => found[0].Directory,
                0 when profiles.Count == 0 => throw new ToolArgumentException($"{browser.Name} has no profiles to choose from on this PC"),
                0 => throw new ToolArgumentException($"no {browser.Name} profile matches \"{profileQuery}\". Its profiles: {ProfileNames(profiles)}. Ask the user which one."),
                _ => throw new ToolArgumentException($"{found.Count} {browser.Name} profiles match \"{profileQuery}\": {ProfileNames(found)}. Ask the user which one (they can say its name or email)."),
            };
            note += $" in profile \"{found[0].DisplayName}\"";
        }
        else if (!isLaunch && _lastBrowser is { } last && last.Browser.Key == browser.Key)
        {
            dir = last.ProfileDir;
        }

        var parts = new List<string>();
        if (dir is not null && browser.UserData is not null)
        {
            parts.Add($"--profile-directory=\"{dir}\"");
        }

        if (wantPrivate)
        {
            parts.Add(Browsers.PrivateFlag(browser));
            note += " in a private window";
        }

        if (isLaunch && Browsers.Identify(target)?.Key == browser.Key && arguments.Length > 0)
        {
            parts.Add(arguments);
        }

        if (url is not null)
        {
            // A running browser hands a bare URL to its last window, which may be on another
            // virtual desktop or be one the user is using: give the task its own window here.
            if (!wantPrivate)
            {
                parts.Add(browser.Key == "firefox" ? "-new-window" : "--new-window");
            }

            parts.Add(url);
        }

        return (Browsers.AppPath(browser.Key + ".exe") ?? browser.Key, string.Join(' ', parts), note, browser, dir, wantPrivate);

        static string ProfileNames(IEnumerable<BrowserProfile> profiles) =>
            string.Join(", ", profiles.Select(p => p.AccountName is { } a && !string.Equals(a, p.DisplayName, StringComparison.OrdinalIgnoreCase) ? $"\"{p.DisplayName}\" ({a})" : $"\"{p.DisplayName}\""));
    }

    /// <summary>http(s) and www. addresses, and bare domains such as youtube.com or m.youtube.com/@mkbhd.</summary>
    internal static bool IsWebAddress(string target) =>
        target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || target.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
        || (!target.Contains(' ', StringComparison.Ordinal) && !target.Contains('\\', StringComparison.Ordinal) && !target.Contains(':', StringComparison.Ordinal)
            && System.Text.RegularExpressions.Regex.IsMatch(target, @"^[a-z0-9-]+(\.[a-z0-9-]+)*\.(com|org|net|io|dev|in|co|ai|app|tv|me|edu|gov|uk|us|de|fr|jp|info|xyz|be|gg|ly)(/\S*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    private static string WebUrl(string target) =>
        target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? target : "https://" + target;

    /// <summary>
    /// Makes sure injected input can reach the target: if an elevated window has the foreground,
    /// Windows would drop our input silently, so bring the target forward or fail clearly.
    /// </summary>
    private async Task EnsureInputReachesAsync(CancellationToken ct)
    {
        var fg = InputInjector.ForegroundRoot();
        if (!Elevation.IsAboveUs(fg))
        {
            return;
        }

        if (_observer.Last?.Window is { } target && await WindowControl.FocusAsync(target.Handle, ct).ConfigureAwait(false)
            && !Elevation.IsAboveUs(InputInjector.ForegroundRoot()))
        {
            return;
        }

        throw new InvalidOperationException(
            $"the active window ({WindowList.ProcessOf(fg)}) runs as administrator, so Windows blocks Skywin's mouse and keyboard input. " +
            "Use invoke/set_value/toggle, or ask the user to switch to the target window.");
    }

    private async Task<nint> FocusTargetAsync(CancellationToken ct)
    {
        var window = _observer.Last?.Window ?? throw new InvalidOperationException("no target window; look at the screen first");
        if (!await WindowControl.FocusAsync(window.Handle, ct).ConfigureAwait(false))
        {
            await EnsureInputReachesAsync(ct).ConfigureAwait(false);
            throw new InvalidOperationException($"could not bring \"{window.Title}\" to the front; nothing was typed");
        }

        return window.Handle;
    }

    private static string Done(string? error, string success) => error is null ? success : throw new InvalidOperationException(error);

    private static string Short(string s, int max = 40) =>
        s.Length <= max ? s : string.Create(CultureInfo.InvariantCulture, $"{s[..max]}…");
}
