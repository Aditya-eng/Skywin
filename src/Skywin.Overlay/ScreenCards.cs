using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Skywin.Overlay;

/// <summary>Where a text card goes on screen.</summary>
public enum CardPosition
{
    /// <summary>Top centre, below the "in control" banner.</summary>
    Top,

    /// <summary>Middle of the screen.</summary>
    Center,

    /// <summary>Bottom centre, above the taskbar.</summary>
    Bottom,

    /// <summary>Bottom-right corner (out of the way).</summary>
    Corner,
}

/// <summary>Colours for on-screen text: names or #RRGGBB, with readable text picked for a background.</summary>
public static class CardColors
{
    /// <summary>The default card background (near-black).</summary>
    public static readonly Color DefaultBackground = Color.FromArgb(0xF2, 0x1E, 0x1E, 0x1E);

    /// <summary>
    /// A colour from a name (white, black, grey, the annotation colours, navy, teal, pink, …) or
    /// hex (#RGB, #RRGGBB, #AARRGGBB). False for anything else.
    /// </summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        var s = text?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(s))
        {
            return false;
        }

        if (s[0] == '#')
        {
            var hex = s[1..];
            if (hex.Length == 3)
            {
                hex = string.Concat(hex.Select(c => new string(c, 2)));
            }

            if (hex.Length is 6 or 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            {
                color = hex.Length == 6
                    ? Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v)
                    : Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                return true;
            }

            return false;
        }

        Color? named = s.Replace(" ", string.Empty, StringComparison.Ordinal) switch
        {
            "white" => Colors.White,
            "black" => Color.FromRgb(0x12, 0x12, 0x12),
            "grey" or "gray" => Color.FromRgb(0x75, 0x75, 0x75),
            "lightgrey" or "lightgray" => Color.FromRgb(0xE0, 0xE0, 0xE0),
            "darkgrey" or "darkgray" => Color.FromRgb(0x42, 0x42, 0x42),
            "navy" or "darkblue" => Color.FromRgb(0x1A, 0x23, 0x7E),
            "lightblue" => Color.FromRgb(0xBB, 0xDE, 0xFB),
            "teal" => Color.FromRgb(0x00, 0x89, 0x7B),
            "cyan" => Color.FromRgb(0x00, 0xBC, 0xD4),
            "lime" => Color.FromRgb(0xC0, 0xCA, 0x33),
            "brown" => Color.FromRgb(0x6D, 0x4C, 0x41),
            "gold" => Color.FromRgb(0xFF, 0xC1, 0x07),
            "darkgreen" => Color.FromRgb(0x1B, 0x5E, 0x20),
            "lightgreen" => Color.FromRgb(0xC8, 0xE6, 0xC9),
            "lightyellow" or "cream" => Color.FromRgb(0xFF, 0xF9, 0xC4),
            "pink" or "blue" or "green" or "orange" or "red" or "yellow" or "purple" => MarkColors.Named(s),
            _ => null,
        };
        if (named is { } n)
        {
            color = n;
            return true;
        }

        return false;
    }

    /// <summary>Black or white, whichever reads better on <paramref name="background"/>.</summary>
    public static Color TextFor(Color background)
    {
        var luminance = ((0.299 * background.R) + (0.587 * background.G) + (0.114 * background.B)) / 255;
        return luminance > 0.6 ? Color.FromRgb(0x12, 0x12, 0x12) : Colors.White;
    }

    /// <summary>
    /// The text and background to use: the requested ones where they parse, a readable text colour
    /// for a requested background, and the defaults otherwise.
    /// </summary>
    public static (Color Text, Color Background) Resolve(string? text, string? background)
    {
        var bg = TryParse(background, out var b) ? b : DefaultBackground;
        var fg = TryParse(text, out var t) ? t : TextFor(bg);
        return (fg, bg);
    }
}

/// <summary>
/// Skywin's on-screen text card: an answer, a note or a reply the user should read, shown on top of
/// everything with a × to close it. The text can be selected and copied. It never takes focus,
/// stays out of screen captures, and only one is up at a time (a new one replaces it).
/// Call from the UI thread.
/// </summary>
public sealed class TextCard
{
    /// <summary>Window title (UI Automation name).</summary>
    public const string Title = "Skywin note";

    private FloatingWindow? _window;

    /// <summary>True while a card is on screen.</summary>
    public bool IsShowing => _window is not null;

    /// <summary>Raised when the user closes the card with ×.</summary>
    public event Action? Closed;

    /// <summary>Shows <paramref name="text"/> (replacing any card on screen).</summary>
    /// <param name="text">What to show.</param>
    /// <param name="colors">Text and background.</param>
    /// <param name="position">Where on the screen.</param>
    /// <param name="near">An element's bounds to sit next to (physical pixels), or null.</param>
    public void Show(string text, (Color Text, Color Background) colors, CardPosition position = CardPosition.Top, (int X, int Y, int W, int H)? near = null)
    {
        Hide();
        var window = new FloatingWindow(Title, clickThrough: false)
        {
            Content = CreateContent(text, colors, out var close),
            Placement = (size, work) => Place(position, near, size, work),
        };
        close.Click += (_, _) =>
        {
            Hide();
            Closed?.Invoke();
        };
        _window = window;
        window.Show();
    }

    /// <summary>The card's visual (also used to render previews).</summary>
    internal static FrameworkElement CreateContent(string text, (Color Text, Color Background) colors, out Button close)
    {
        var fg = Frozen(colors.Text);
        var dim = Frozen(Color.FromArgb(0xB0, colors.Text.R, colors.Text.G, colors.Text.B));
        var body = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = fg,
            FontSize = 16,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            MaxWidth = 520,
            MinWidth = 160,
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Cursor = Cursors.IBeam,
            Padding = new Thickness(0),
        };
        close = new Button
        {
            Content = "×",
            ToolTip = "Close",
            Foreground = dim,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 18,
            Padding = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
        };
        AutomationName(close, "Close note");
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = "Skywin", Foreground = dim, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);

        return new Border
            {
                Background = Frozen(colors.Background),
                BorderBrush = Frozen(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 8, 10, 14),
                Child = stack,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 },
                Margin = new Thickness(10),
            };
    }

    /// <summary>Removes the card, if any.</summary>
    public void Hide()
    {
        var w = _window;
        _window = null;
        w?.Close();
    }

    /// <summary>True when <paramref name="hwnd"/> is the card's window.</summary>
    public bool Owns(nint hwnd) => _window is { } w && w.Handle == hwnd;

    /// <summary>Where a card of <paramref name="size"/> goes in the work area <paramref name="work"/>.</summary>
    internal static (int X, int Y) Place(CardPosition position, (int X, int Y, int W, int H)? near, (int W, int H) size, (int X, int Y, int W, int H) work)
    {
        if (near is { W: > 0, H: > 0 })
        {
            return ConfirmPrompt.Place(near, size.W, size.H, work);
        }

        var centre = work.X + ((work.W - size.W) / 2);
        return position switch
        {
            CardPosition.Center => (centre, work.Y + ((work.H - size.H) / 2)),
            CardPosition.Bottom => (centre, work.Y + work.H - size.H - 16),
            CardPosition.Corner => (work.X + work.W - size.W - 16, work.Y + work.H - size.H - 16),
            _ => (centre, work.Y + 56),
        };
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static void AutomationName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);
}

/// <summary>
/// A small bar under the "in control" banner with Pause / Resume / Stop, so the session can be
/// controlled even while the panel is minimised. While Skywin is acting, clicks pass through it
/// (it can never be in the agent's way, and the agent can never press it); moving the mouse pauses
/// Skywin, which makes the buttons clickable. Call from the UI thread.
/// </summary>
public sealed class ControlPill
{
    /// <summary>Window title (UI Automation name).</summary>
    public const string Title = "Skywin controls";

    private FloatingWindow? _window;
    private TextBlock? _status;
    private Button? _pause;
    private Border? _card;

    /// <summary>The user pressed Pause (or Resume, when paused).</summary>
    public event Action<bool>? PauseToggled;

    /// <summary>The user pressed Stop.</summary>
    public event Action? StopClicked;

    /// <summary>True while the pill is on screen.</summary>
    public bool IsShowing => _window is not null;

    /// <summary>Shows or updates the pill.</summary>
    /// <param name="status">Short status ("Working", "Live · 12 min").</param>
    /// <param name="paused">The user has control: buttons are clickable and show Resume.</param>
    /// <param name="accent">State colour (green running, orange paused).</param>
    public void Show(string status, bool paused, Color accent)
    {
        if (_window is null)
        {
            (_card, _status, _pause, var stop) = CreateContent();
            _pause.Click += (_, _) => PauseToggled?.Invoke(_pause.Tag is true);
            stop.Click += (_, _) => StopClicked?.Invoke();
            _window = new FloatingWindow(Title, clickThrough: true)
            {
                Content = _card,
                Placement = (size, work) => (work.X + ((work.W - size.W) / 2), work.Y + 40),
            };
            _window.Show();
        }

        Update(_card!, _status!, _pause!, status, paused, accent);
        _window.ClickThrough = !paused;
    }

    /// <summary>The pill's visual (also used to render previews).</summary>
    internal static (Border Card, TextBlock Status, Button Pause, Button Stop) CreateContent()
    {
        var status = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0), MaxWidth = 560, TextTrimming = TextTrimming.CharacterEllipsis };
        var pause = MakeButton("Pause");
        var stop = MakeButton("■ Stop");
        stop.Background = Frozen(Color.FromRgb(0xC6, 0x28, 0x28));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(status);
        row.Children.Add(pause);
        row.Children.Add(stop);
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10, 4, 4, 4),
            Child = row,
            BorderThickness = new Thickness(2),
            Background = Frozen(Color.FromArgb(0xE6, 0x1E, 0x1E, 0x1E)),
            Margin = new Thickness(6),
        };
        return (card, status, pause, stop);
    }

    /// <summary>Shows a state on the pill's visual.</summary>
    internal static void Update(Border card, TextBlock statusText, Button pause, string status, bool paused, Color accent)
    {
        statusText.Text = status;
        pause.Content = paused ? "▶ Resume" : "⏸ Pause";
        pause.Tag = paused;
        card.BorderBrush = Frozen(accent);
    }

    /// <summary>Removes the pill.</summary>
    public void Hide()
    {
        var w = _window;
        _window = null;
        w?.Close();
    }

    /// <summary>True when <paramref name="hwnd"/> is the pill's window.</summary>
    public bool Owns(nint hwnd) => _window is { } w && w.Handle == hwnd;

    private static Button MakeButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(10, 3, 10, 3),
        Margin = new Thickness(2, 0, 2, 0),
        Foreground = Brushes.White,
        Background = Frozen(Color.FromRgb(0x42, 0x42, 0x42)),
        BorderThickness = new Thickness(0),
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Cursor = Cursors.Hand,
    };

    private static SolidColorBrush Frozen(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}

/// <summary>
/// A borderless, topmost tool window that never takes focus and is excluded from screen capture,
/// placed in physical pixels on the primary monitor's work area once its size is known.
/// </summary>
internal sealed partial class FloatingWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

    private bool _clickThrough;

    public FloatingWindow(string title, bool clickThrough)
    {
        _clickThrough = clickThrough;
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Left = -32000;
        Top = -32000;
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            ApplyStyle();
            SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE);
        };
        ContentRendered += (_, _) => Position();
        SizeChanged += (_, _) =>
        {
            if (IsLoaded)
            {
                Position();
            }
        };
    }

    /// <summary>The native window handle (0 before it is shown).</summary>
    public nint Handle { get; private set; }

    /// <summary>Picks the top-left corner from the window's size and the work area.</summary>
    public Func<(int W, int H), (int X, int Y, int W, int H), (int X, int Y)>? Placement { get; init; }

    /// <summary>While true, mouse clicks pass through to the window underneath.</summary>
    public bool ClickThrough
    {
        get => _clickThrough;
        set
        {
            if (_clickThrough != value)
            {
                _clickThrough = value;
                ApplyStyle();
            }
        }
    }

    private void ApplyStyle()
    {
        if (Handle == 0)
        {
            return;
        }

        var style = GetWindowLongPtrW(Handle, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_LAYERED;
        style = _clickThrough ? style | WS_EX_TRANSPARENT : style & ~(nint)WS_EX_TRANSPARENT;
        SetWindowLongPtrW(Handle, GWL_EXSTYLE, style);
    }

    private void Position()
    {
        if (Handle == 0 || Placement is null)
        {
            return;
        }

        GetWindowRect(Handle, out var r);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */), ref info);
        var m = info.rcWork;
        var work = (m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
        var size = (r.Right - r.Left, r.Bottom - r.Top);
        var (x, y) = Placement(size, work);
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Left + work.Item3 - size.Item1));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Top + work.Item4 - size.Item2));
        SetWindowPos(Handle, -1, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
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

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(POINT point, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
}
