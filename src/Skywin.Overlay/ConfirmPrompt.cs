using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Skywin.Overlay;

/// <summary>
/// The approval prompt for a risky action, shown right next to where the action would land
/// (the target is outlined on the overlay meanwhile). It never takes focus from the app being
/// worked on, stays out of screen captures, and denies by default: only an explicit Allow
/// returns true. Call from the UI thread.
/// </summary>
public static partial class ConfirmPrompt
{
    /// <summary>Window title (UI Automation name), for tests and screen readers.</summary>
    public const string Title = "Skywin needs your OK";

    private static readonly Brush Card = Frozen(Color.FromArgb(0xF5, 0x1E, 0x1E, 0x1E));
    private static readonly Brush Accent = Frozen(Color.FromRgb(0xFB, 0x8C, 0x00));
    private static readonly Brush AllowBrush = Frozen(Color.FromRgb(0x2E, 0x7D, 0x32));
    private static readonly Brush Muted = Frozen(Color.FromRgb(0xBD, 0xBD, 0xBD));

    /// <summary>
    /// Shows the prompt. <paramref name="target"/> is the action's target in physical screen
    /// pixels (null: top centre of the primary screen).
    /// </summary>
    public static Task<bool> AskAsync(ScreenOverlay? overlay, (int X, int Y, int W, int H)? target, string summary, string reason, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds));
        var window = new PromptWindow();

        var allow = MakeButton("Allow", AllowBrush);
        var deny = MakeButton(Deny(remaining), new SolidColorBrush(Color.FromRgb(0x42, 0x42, 0x42)));
        var bar = new Border { Height = 3, Background = Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 320, CornerRadius = new CornerRadius(2) };
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };

        void Finish(bool approved)
        {
            timer.Stop();
            if (tcs.TrySetResult(approved))
            {
                overlay?.SetConfirmTarget(null);
                window.Close();
            }
        }

        timer.Tick += (_, _) =>
        {
            var left = timeout - (DateTime.UtcNow - started);
            bar.Width = Math.Max(0, 320 * (left / timeout));
            var secs = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
            if (secs != remaining)
            {
                remaining = secs;
                deny.Content = Deny(remaining);
            }

            if (left <= TimeSpan.Zero)
            {
                Finish(false);
            }
        };
        allow.Click += (_, _) => Finish(true);
        deny.Click += (_, _) => Finish(false);
        window.Closed += (_, _) => Finish(false);
        var reg = ct.Register(() => window.Dispatcher.BeginInvoke(() => Finish(false)));
        _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        allow.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(allow);
        buttons.Children.Add(deny);

        var body = new StackPanel { Width = 320 };
        body.Children.Add(new TextBlock { Text = "⚠ Skywin needs your OK", Foreground = Accent, FontWeight = FontWeights.Bold, FontSize = 13 });
        body.Children.Add(new TextBlock { Text = summary, Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        body.Children.Add(new TextBlock { Text = reason, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        body.Children.Add(new TextBlock { Text = "Nothing happens unless you press Allow.", Foreground = Muted, FontSize = 11, Margin = new Thickness(0, 6, 0, 8) });
        body.Children.Add(bar);
        body.Children.Add(buttons);

        window.Content = new Border
        {
            Background = Card,
            BorderBrush = Accent,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Child = body,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.5 },
            Margin = new Thickness(8),
        };

        window.Placement = target;
        overlay?.SetConfirmTarget(target);
        timer.Start();
        window.Show();
        return tcs.Task;
    }

    private static string Deny(int seconds) => string.Create(CultureInfo.InvariantCulture, $"Deny ({seconds})");

    private static Button MakeButton(string text, Brush background) => new()
    {
        Content = text,
        Padding = new Thickness(18, 6, 18, 6),
        Foreground = Brushes.White,
        Background = background,
        BorderThickness = new Thickness(0),
        FontWeight = FontWeights.SemiBold,
        Cursor = System.Windows.Input.Cursors.Hand,
    };

    private static SolidColorBrush Frozen(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    /// <summary>Puts a window of the given physical size next to the target, inside the target's monitor.</summary>
    internal static (int X, int Y) Place((int X, int Y, int W, int H)? target, int width, int height, (int X, int Y, int W, int H) monitor)
    {
        const int gap = 14;
        if (target is not { } t || t.W <= 0 || t.H <= 0 || (t.W > monitor.W * 0.7 && t.H > monitor.H * 0.7))
        {
            // No precise place (or the whole window): top centre, below the "in control" banner.
            return (monitor.X + ((monitor.W - width) / 2), monitor.Y + 56);
        }

        var x = t.X + (t.W / 2) - (width / 2);
        var y = t.Y + t.H + gap;
        if (y + height > monitor.Y + monitor.H)
        {
            y = t.Y - height - gap; // no room below: go above
        }

        if (y < monitor.Y)
        {
            y = monitor.Y + gap;
            x = t.X + t.W + gap; // no room above either: beside it
            if (x + width > monitor.X + monitor.W)
            {
                x = t.X - width - gap;
            }
        }

        x = Math.Clamp(x, monitor.X + 4, Math.Max(monitor.X + 4, monitor.X + monitor.W - width - 4));
        y = Math.Clamp(y, monitor.Y + 4, Math.Max(monitor.Y + 4, monitor.Y + monitor.H - height - 4));
        return (x, y);
    }

    private sealed partial class PromptWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
        private const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        public PromptWindow()
        {
            Title = ConfirmPrompt.Title;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Left = -32000; // positioned in physical pixels once its size is known
            Top = -32000;
            SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                SetWindowLongPtrW(hwnd, GWL_EXSTYLE, GetWindowLongPtrW(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST);
                SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
            };
            ContentRendered += (_, _) => Position();
        }

        public (int X, int Y, int W, int H)? Placement { get; set; }

        private void Position()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            GetWindowRect(hwnd, out var r);
            var anchor = Placement is { } t && t.W > 0 ? new POINT { X = t.X + (t.W / 2), Y = t.Y + (t.H / 2) } : default;
            var monitor = MonitorFromPoint(anchor, 1 /* MONITOR_DEFAULTTOPRIMARY */);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfoW(monitor, ref info);
            var m = info.rcWork;
            var (x, y) = Place(Placement, r.Right - r.Left, r.Bottom - r.Top, (m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top));
            SetWindowPos(hwnd, -1, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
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
}
