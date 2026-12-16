using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Skywin.Overlay;

/// <summary>Kinds of mark the agent can draw.</summary>
public enum MarkShape
{
    Box,
    Circle,
    Arrow,
    Label,
}

/// <summary>
/// Transparent, click-through, topmost windows (one per monitor) that draw what Skywin is doing:
/// an "in control" banner, a ring around the cursor, a flash on each action's target before it
/// runs, and annotations for teaching. They take no input and are excluded from screen capture,
/// so they never confuse the agent's own screenshots or steal a click. All coordinates are
/// physical screen pixels. Call from the UI thread.
/// </summary>
public sealed partial class ScreenOverlay : IDisposable
{
    private static readonly Brush Accent = Frozen(Color.FromRgb(0xE9, 0x1E, 0x63));
    private static readonly Brush PreviewBrush = Frozen(Color.FromRgb(0x29, 0x79, 0xFF));
    private static readonly Brush LabelBack = Frozen(Color.FromArgb(0xE6, 0x21, 0x21, 0x21));

    private readonly List<OverlayWindow> _windows = [];
    private readonly List<(int X, int Y, int W, int H, MarkShape Shape, string? Text)> _marks = [];
    private readonly DispatcherTimer _cursorTimer;
    private (int X, int Y, int W, int H, string Label)? _preview;
    private DispatcherTimer? _previewTimer;
    private (string Text, Color Color)? _banner;
    private bool _cursorRing;

    /// <summary>Creates overlay windows covering every monitor.</summary>
    public ScreenOverlay()
        : this(excludeFromCapture: true)
    {
    }

    /// <summary>Tests turn capture exclusion off to prove the overlay really draws.</summary>
    internal ScreenOverlay(bool excludeFromCapture)
    {
        foreach (var monitor in Monitors())
        {
            var w = new OverlayWindow(monitor, excludeFromCapture);
            w.Show();
            _windows.Add(w);
        }

        _cursorTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Redraw(), Dispatcher.CurrentDispatcher);
    }

    /// <summary>Monitor rectangles covered (physical pixels).</summary>
    public IReadOnlyList<Int32Rect> Screens => _windows.Select(w => w.Monitor).ToList();

    /// <summary>Shows or hides the top banner ("Skywin is in control · Esc Esc stops").</summary>
    public void SetBanner(string? text, Color color)
    {
        _banner = text is null ? null : (text, color);
        Redraw();
    }

    /// <summary>Draws a ring that follows the mouse (while the agent is in control).</summary>
    public void SetCursorRing(bool on)
    {
        _cursorRing = on;
        if (on)
        {
            _cursorTimer.Start();
        }
        else
        {
            _cursorTimer.Stop();
        }

        Redraw();
    }

    /// <summary>Flashes the target of the next action with a label, for <paramref name="duration"/>.</summary>
    public void ShowPreview(int x, int y, int width, int height, string label, TimeSpan duration)
    {
        _preview = (x, y, width, height, label);
        _previewTimer?.Stop();
        _previewTimer = new DispatcherTimer(duration, DispatcherPriority.Normal, (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            _preview = null;
            Redraw();
        }, Dispatcher.CurrentDispatcher);
        _previewTimer.Start();
        Redraw();
    }

    /// <summary>Adds a persistent mark (teaching mode, "show me where").</summary>
    public void Annotate(MarkShape shape, int x, int y, int width, int height, string? text)
    {
        _marks.Add((x, y, width, height, shape, text));
        Redraw();
    }

    /// <summary>Removes all marks and any preview.</summary>
    public void Clear()
    {
        _marks.Clear();
        _preview = null;
        Redraw();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _cursorTimer.Stop();
        _previewTimer?.Stop();
        foreach (var w in _windows)
        {
            w.Close();
        }

        _windows.Clear();
    }

    private void Redraw()
    {
        GetCursorPos(out var cursor);
        foreach (var w in _windows)
        {
            var c = w.Canvas;
            c.Children.Clear();
            var scale = VisualTreeHelper.GetDpi(w).DpiScaleX;
            var origin = w.Monitor;

            Point P(int x, int y) => new((x - origin.X) / scale, (y - origin.Y) / scale);
            double L(int v) => v / scale;

            foreach (var m in _marks)
            {
                DrawMark(c, m.Shape, P(m.X, m.Y), L(m.W), L(m.H), m.Text, Accent);
            }

            if (_preview is { } p)
            {
                DrawMark(c, p.W > 0 && p.H > 0 ? MarkShape.Box : MarkShape.Circle, P(p.X, p.Y), L(p.W), L(p.H), p.Label, PreviewBrush);
            }

            if (_cursorRing)
            {
                var at = P(cursor.X, cursor.Y);
                Place(c, new Ellipse { Width = 34, Height = 34, Stroke = Accent, StrokeThickness = 3 }, at.X - 17, at.Y - 17);
            }

            if (_banner is { } b && w.IsPrimary)
            {
                var banner = new Border
                {
                    Background = new SolidColorBrush(b.Color),
                    CornerRadius = new CornerRadius(0, 0, 10, 10),
                    Padding = new Thickness(18, 6, 18, 8),
                    Child = new TextBlock { Text = b.Text, Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI") },
                };
                banner.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Place(c, banner, (w.ActualWidth - banner.DesiredSize.Width) / 2, 0);
            }

            // Thick edge around the screen while in control, so it's obvious from anywhere.
            if (_banner is { } edge)
            {
                Place(c, new Rectangle { Width = w.ActualWidth, Height = w.ActualHeight, Stroke = new SolidColorBrush(edge.Color), StrokeThickness = 4 }, 0, 0);
            }
        }
    }

    private static void DrawMark(Canvas c, MarkShape shape, Point at, double width, double height, string? text, Brush brush)
    {
        const double pad = 4;
        switch (shape)
        {
            case MarkShape.Box:
                Place(c, new Rectangle { Width = Math.Max(width, 8) + (2 * pad), Height = Math.Max(height, 8) + (2 * pad), Stroke = brush, StrokeThickness = 3, RadiusX = 4, RadiusY = 4 }, at.X - pad, at.Y - pad);
                break;
            case MarkShape.Circle:
                var d = Math.Max(Math.Max(width, height) * 1.3, 36);
                var cx = at.X + (width / 2);
                var cy = at.Y + (height / 2);
                Place(c, new Ellipse { Width = d, Height = d, Stroke = brush, StrokeThickness = 3 }, cx - (d / 2), cy - (d / 2));
                break;
            case MarkShape.Arrow:
                // Arrow pointing at the target's left edge from the upper left.
                var tip = new Point(at.X - 2, at.Y + (height / 2));
                var tail = new Point(tip.X - 70, tip.Y - 50);
                c.Children.Add(new Line { X1 = tail.X, Y1 = tail.Y, X2 = tip.X, Y2 = tip.Y, Stroke = brush, StrokeThickness = 4 });
                c.Children.Add(new Polygon { Points = [tip, new Point(tip.X - 18, tip.Y - 3), new Point(tip.X - 9, tip.Y - 15)], Fill = brush });
                at = tail with { Y = tail.Y - 26 };
                width = 0;
                break;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            var label = new Border
            {
                Background = LabelBack,
                BorderBrush = brush,
                BorderThickness = new Thickness(0, 0, 0, 3),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), MaxWidth = 360, TextWrapping = TextWrapping.Wrap },
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var top = shape == MarkShape.Arrow ? at.Y : at.Y - label.DesiredSize.Height - 8;
            Place(c, label, at.X, Math.Max(top, 2));
        }
    }

    private static void Place(Canvas c, UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        c.Children.Add(e);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static List<(Int32Rect Rect, bool Primary)> Monitors()
    {
        var list = new List<(Int32Rect, bool)>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfoW(monitor, ref info))
            {
                var r = info.rcMonitor;
                list.Add((new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), (info.dwFlags & 1) != 0));
            }

            return true;
        }, 0);
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT point);

    /// <summary>One monitor's overlay.</summary>
    private sealed partial class OverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
        private const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        private readonly bool _excludeFromCapture;

        public OverlayWindow((Int32Rect Rect, bool Primary) monitor, bool excludeFromCapture)
        {
            _excludeFromCapture = excludeFromCapture;
            Monitor = monitor.Rect;
            IsPrimary = monitor.Primary;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            Title = "Skywin overlay";
            Canvas = new Canvas { ClipToBounds = true, IsHitTestVisible = false };
            Content = Canvas;
            SourceInitialized += (_, _) => Configure();
        }

        public Int32Rect Monitor { get; }

        public bool IsPrimary { get; }

        public Canvas Canvas { get; }

        private void Configure()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, GetWindowLongPtrW(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE);

            // Keep the overlay out of screenshots (ours and other apps'); Windows 10 2004+.
            if (_excludeFromCapture)
            {
                SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
            }
            SetWindowPos(hwnd, -1, Monitor.X, Monitor.Y, Monitor.Width, Monitor.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        [LibraryImport("user32.dll")]
        private static partial nint GetWindowLongPtrW(nint hwnd, int index);

        [LibraryImport("user32.dll")]
        private static partial nint SetWindowLongPtrW(nint hwnd, int index, nint value);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    }
}
