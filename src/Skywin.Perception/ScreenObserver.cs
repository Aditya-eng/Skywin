using System.Globalization;
using System.Text;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;
using Skywin.Perception.Windows;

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

    /// <summary>The most recent observation.</summary>
    public Observation? Last { get; private set; }

    /// <summary>Reads the target window. Returns null when no window is available.</summary>
    public Observation? Observe(bool forceFull = false)
    {
        var target = TargetSelector();
        if (target is null)
        {
            return null;
        }

        var snapshot = Reader.ReadWindow(target.Handle);
        string text;
        var isDiff = false;
        if (!forceFull && Last is { } prev && prev.Window.Handle == target.Handle)
        {
            var diff = UiTreeDiff.Diff(prev.Snapshot.Root, snapshot.Root, _format);
            text = diff.Length == 0 ? "(no visible change)\n" : diff;
            isDiff = true;
        }
        else
        {
            text = UiTreeFormatter.Format(snapshot, _format);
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
        return Last;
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
        var marks = Last is { } o && o.Window.Handle == target.Handle
            ? SetOfMarks.MarkableNodes(o.Snapshot.Root, target.Bounds)
            : [];
        using var bmp = SetOfMarks.Draw(frame, marks);
        return SetOfMarks.EncodeJpeg(bmp, quality: 70);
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
