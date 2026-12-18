using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Skywin.Perception.Uia;

namespace Skywin.Perception.Windows;

/// <summary>A visible top-level window.</summary>
public sealed record WindowInfo(nint Handle, string Title, string ProcessName, int ProcessId, PixelRect Bounds);

/// <summary>Finds top-level windows in z-order, skipping Skywin's own.</summary>
public static partial class WindowList
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const int DWMWA_CLOAKED = 14;

    private delegate bool EnumProc(nint hwnd, nint lParam);

    /// <summary>Visible, non-minimised, titled top-level windows from front to back, excluding this process.</summary>
    public static IReadOnlyList<WindowInfo> Visible()
    {
        var own = Environment.ProcessId;
        var list = new List<WindowInfo>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h) || (GetWindowLongPtrW(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0
                || (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, 4) == 0 && cloaked != 0))
            {
                return true;
            }

            var title = Title(h);
            GetWindowThreadProcessId(h, out var pid);
            if (title.Length == 0 || pid == own)
            {
                return true;
            }

            list.Add(new WindowInfo(h, title, ProcessName((int)pid), (int)pid, Capture.ScreenCapture.WindowBounds(h)));
            return true;
        }, 0);
        return list;
    }

    /// <summary>
    /// The window the agent should work on: the foreground window, or, when that is Skywin's
    /// own panel, the frontmost other window.
    /// </summary>
    public static WindowInfo? Target()
    {
        var fg = UiaTreeReader.ForegroundWindow();
        var visible = Visible();
        return visible.FirstOrDefault(w => w.Handle == fg) ?? (visible.Count > 0 ? visible[0] : null);
    }

    /// <summary>
    /// Like <see cref="Target"/>, but never <paramref name="skip"/> (e.g. the terminal an MCP
    /// client runs in): then the front-most other window.
    /// </summary>
    public static WindowInfo? TargetSkipping(nint skip)
    {
        if (skip == 0)
        {
            return Target();
        }

        var fg = UiaTreeReader.ForegroundWindow();
        var visible = Visible().Where(w => w.Handle != skip).ToList();
        return visible.FirstOrDefault(w => w.Handle == fg) ?? (visible.Count > 0 ? visible[0] : null);
    }

    /// <summary>True when the window belongs to this process (the Skywin panel or overlay).</summary>
    public static bool IsOwn(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == Environment.ProcessId;
    }

    /// <summary>Top-level window under a screen point.</summary>
    public static nint RootAt(int x, int y)
    {
        var h = WindowFromPoint(new Point { X = x, Y = y });
        return h == 0 ? 0 : GetAncestor(h, 2);
    }

    /// <summary>Process name for a window.</summary>
    public static string ProcessOf(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return ProcessName((int)pid);
    }

    /// <summary>Window title.</summary>
    public static string Title(nint hwnd)
    {
        var len = GetWindowTextLengthW(hwnd);
        if (len <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[len + 1];
        var n = GetWindowTextW(hwnd, buffer, buffer.Length);
        return new string(buffer, 0, n);
    }

    private static string ProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            return "unknown";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hwnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetWindowTextW(nint hwnd, [Out] char[] text, int max);

    [LibraryImport("user32.dll")]
    private static partial long GetWindowLongPtrW(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(Point p);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);
}
