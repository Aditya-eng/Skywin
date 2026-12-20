using System.Globalization;
using System.Text;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;
using Skywin.Perception.Windows;
using Skywin.Perception.Search;

namespace Skywin.Perception;

/// <summary>What the agent sees at one moment.</summary>
/// <param name="Window">The target window.</param>
/// <param name="Snapshot">Its accessibility tree.</param>
/// <param name="Text">Text for the model: the full tree, or only what changed.</param>
/// <param name="IsDiff">True when <paramref name="Text"/> is a diff against the previous observation.</param>
public sealed record Observation(WindowInfo Window, UiSnapshot Snapshot, string Text, bool IsDiff)
{
    /// <summary>True when the tree is too sparse to work from text alone (canvas apps, unbuilt web views).</summary>
    public bool NeedsPixels => Snapshot.Count < 12;
}

/// <summary>
/// One place that turns "what is on screen" into model input: picks the target window,
/// reads it, sends a diff when it is the same window as last time, and grabs marked screenshots.
/// Call from a background thread.
/// </summary>
public sealed class ScreenObserver : IDisposable
{
    private readonly UiaChangeWatcher _watcher = new();
    private readonly FormatOptions _format;
    private nint _watching;
    private bool _unreadable;
    private readonly Dictionary<string, TimeSpan> _slowest = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates an observer.</summary>
    public ScreenObserver(ReaderOptions? reader = null, FormatOptions? format = null)
    {
        Registry = new ElementRegistry();
        Reader = new UiaTreeReader(Registry, reader);
        Actions = new UiaElementActions(Reader);
        _format = format ?? new FormatOptions();
    }

    /// <summary>Element ids for this session.</summary>
    public ElementRegistry Registry { get; }

    /// <summary>The UIA reader.</summary>
    public UiaTreeReader Reader { get; }

    /// <summary>Pattern-based actions on elements by id.</summary>
    public UiaElementActions Actions { get; }

    /// <summary>Picks the window to work on. Default: foreground, or front-most window that is not Skywin's.</summary>
    public Func<WindowInfo?> TargetSelector { get; set; } = WindowList.Target;

    /// <summary>
    /// The longest one screen read may take in total, retries included, before the agent gets a
    /// "could not read" view and a screenshot instead. Slow apps get time; closing windows get retried.
    /// </summary>
    public TimeSpan ReadBudget { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Raised after a read that took over 2 s or needed retries: process, total time, failed attempts.</summary>
    public event Action<string, TimeSpan, int>? SlowRead;

    /// <summary>The most recent observation.</summary>
    public Observation? Last { get; private set; }

    /// <summary>Reads the target window. Returns null when no window is available.</summary>
    public Observation? Observe(bool forceFull = false)
    {
        var (target, snapshot) = ReadTarget();
        if (target is null)
        {
            return null;
        }

        if (snapshot is null)
        {
            // The app did not answer in time (busy browsers do this). Don't end the session:
            // hand back a near-empty view, which makes the agent take a screenshot instead.
            _unreadable = true;
            ReferenceFrame = null;
            var stub = new UiNode(0, "window", target.Title, null, null, target.Bounds, default, []);
            Last = new Observation(target, new UiSnapshot(stub, target.ProcessName, 0, TimeSpan.Zero),
                $"<screen app=\"{target.ProcessName}\" window=\"{Escape(target.Title)}\" view=\"unreadable\">\n" +
                "(The app did not answer the accessibility request in time; it may still be loading. " +
                "Use look to see it, or wait a moment and try again.)\n</screen>", false);
            return Last;
        }

        string text;
        var isDiff = false;
        if (_unreadable)
        {
            forceFull = true;
            _unreadable = false;
        }

        if (!forceFull && Last is { } prev && prev.Window.Handle == target.Handle)
        {
            var diff = UiTreeDiff.Diff(prev.Snapshot.Root, snapshot.Root, _format);
            text = diff.Length == 0 ? "(no visible change)\n" : diff;
            isDiff = true;
        }
        else
        {
            text = UiTreeFormatter.Format(snapshot, _format) + Below(target);
        }

        if (_watching != target.Handle)
        {
            try
            {
                _watcher.Watch(target.Handle);
                _watching = target.Handle;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // Some windows refuse event subscriptions; settling then falls back to the time limit.
            }
        }

        var header = string.Create(
            CultureInfo.InvariantCulture,
            $"<screen app=\"{target.ProcessName}\" window=\"{Escape(target.Title)}\" view=\"{(isDiff ? "changes" : "full")}\">\n");
        Last = new Observation(target, snapshot, header + text + "</screen>", isDiff);

        // A new text view supersedes any earlier image: coordinates now come from this view.
        // Screenshot() and live video set a fresh reference right after when there is one.
        ReferenceFrame = null;
        return Last;
    }

    /// <summary>Lists what is just below the visible part of the window (see <see cref="PageText.BelowFold"/>).</summary>
    public bool PeekBelow { get; set; } = true;

    private readonly UiaTreeReader _peekReader = new(new ElementRegistry(), new ReaderOptions { SkipOffscreen = false, Timeout = TimeSpan.FromSeconds(5) });

    private string Below(WindowInfo target)
    {
        if (!PeekBelow || target.Bounds.IsEmpty)
        {
            return string.Empty;
        }

        try
        {
            var lines = PageText.BelowFold(_peekReader.ReadWindow(target.Handle).Root, target.Bounds);
            return lines.Count == 0 ? string.Empty
                : "Further down, not visible yet (scroll, or click_text scrolls to it):\n" + string.Join('\n', lines.Select(l => "  · " + l)) + "\n";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return string.Empty; // a glimpse is optional
        }
        catch (TimeoutException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Picks the target window and reads it. A failed read is usually a window that is closing
    /// (Chrome's profile picker right after a profile is chosen: UIA_E_ELEMENTNOTAVAILABLE
    /// 0x80040201, or UIA_E_TIMEOUT 0x80131505 when it hangs while closing), so each retry picks
    /// the target again. Slow apps get a longer limit: 8 s or 4x their slowest read so far,
    /// doubling after each timeout, all within <see cref="ReadBudget"/>.
    /// The snapshot is null when the budget ran out.
    /// </summary>
    private (WindowInfo? Target, UiSnapshot? Snapshot) ReadTarget()
    {
        var total = System.Diagnostics.Stopwatch.StartNew();
        var pause = TimeSpan.FromMilliseconds(200);
        WindowInfo? target = null;
        for (var failures = 0; ; failures++)
        {
            target = TargetSelector();
            if (target is null)
            {
                return (null, null);
            }

            var left = ReadBudget - total.Elapsed;
            var limit = TimeSpan.FromSeconds(8);
            lock (_slowest)
            {
                if (_slowest.TryGetValue(target.ProcessName, out var slow) && slow * 4 > limit)
                {
                    limit = slow * 4;
                }
            }

            limit *= Math.Pow(2, Math.Min(failures, 4));
            Reader.Timeout = limit < left ? limit : (left > TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1));
            try
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                var snapshot = Reader.ReadWindow(target.Handle);
                lock (_slowest)
                {
                    _slowest[target.ProcessName] = _slowest.TryGetValue(target.ProcessName, out var s) && s > one.Elapsed ? s : one.Elapsed;
                }

                if (failures > 0 || total.Elapsed > TimeSpan.FromSeconds(2))
                {
                    SlowRead?.Invoke(target.ProcessName, total.Elapsed, failures);
                }

                return (target, snapshot);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                if (total.Elapsed + pause >= ReadBudget)
                {
                    SlowRead?.Invoke(target.ProcessName, total.Elapsed, failures + 1);
                    return (target, null);
                }

                Thread.Sleep(pause);
                pause = pause * 2 < TimeSpan.FromSeconds(2) ? pause * 2 : TimeSpan.FromSeconds(2);
            }
        }
    }

    /// <summary>Screenshot of the target window with element ids drawn on it, as JPEG.</summary>
    public byte[]? Screenshot()
    {
        var target = Last?.Window ?? TargetSelector();
        if (target is null || target.Bounds.IsEmpty)
        {
            return null;
        }

        var frame = ScreenCapture.Capture(target.Bounds);
        ReferenceFrame = frame;
        var marks = Last is { } o && o.Window.Handle == target.Handle
            ? SetOfMarks.MarkableNodes(o.Snapshot.Root, target.Bounds)
            : [];
        using var bmp = SetOfMarks.Draw(frame, marks);
        return SetOfMarks.EncodeJpeg(bmp, quality: 70);
    }

    /// <summary>
    /// The last image the model saw (a screenshot or a live video frame). Actions aimed at
    /// coordinates are checked against it so they do not land on something that changed since.
    /// </summary>
    public Frame? ReferenceFrame { get; set; }

    /// <summary>
    /// Where an element is now. Null when it no longer exists or has left the screen, so the
    /// caller can refuse to act on a stale target.
    /// </summary>
    public PixelRect? CurrentBounds(int id)
    {
        if (!Reader.TryGetElement(id, out var element))
        {
            return null;
        }

        try
        {
            if (element.GetCurrentPropertyValue(UiaPropertyIds.IsOffscreen) is true)
            {
                return null;
            }

            return element.GetCurrentPropertyValue(UiaPropertyIds.BoundingRectangle) is double[] { Length: 4 } r && !double.IsInfinity(r[0]) && r[2] > 0 && r[3] > 0
                ? new PixelRect((int)r[0], (int)r[1], (int)r[2], (int)r[3])
                : null;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null; // element no longer available
        }
    }

    /// <summary>
    /// Null when the pixels around a screen point look like they did in <see cref="ReferenceFrame"/>
    /// (or there is no reference to compare with); otherwise a short reason.
    /// </summary>
    public string? CheckPixelsFresh(int x, int y)
    {
        if (ReferenceFrame is not { } reference || !Freshness.Covers(reference, x, y))
        {
            return null;
        }

        var region = Freshness.RegionAround(x, y, reference.Bounds);
        if (region.IsEmpty)
        {
            return null;
        }

        var now = ScreenCapture.Capture(region, reference.IncludesOwnWindows);
        var changed = Freshness.ChangedCells(reference, now, region);
        return changed > Freshness.ChangedFraction
            ? string.Create(CultureInfo.InvariantCulture, $"the screen around {x},{y} changed since your last view ({changed:P0} different)")
            : null;
    }

    /// <summary>Finds an element from the last observation by id.</summary>
    public UiNode? Find(int id) => Last?.Snapshot.Root.DescendantsAndSelf().FirstOrDefault(n => n.Id == id);

    /// <summary>Waits until the UI stops changing (or the limit passes).</summary>
    public Task<bool> WaitForSettleAsync(TimeSpan quiet, TimeSpan max, CancellationToken cancellationToken) =>
        _watcher.WaitForQuietAsync(quiet, max, cancellationToken);

    /// <summary>Waits for the next UI change.</summary>
    public Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _watcher.WaitForChangeAsync(timeout, cancellationToken);

    /// <summary>Forgets the previous observation so the next one is a full read.</summary>
    public void Reset()
    {
        Last = null;
        ReferenceFrame = null;
        Registry.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => _watcher.Dispose();

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            sb.Append(c is '"' ? '\'' : c is '<' or '>' ? ' ' : c);
        }

        return sb.ToString();
    }
}
