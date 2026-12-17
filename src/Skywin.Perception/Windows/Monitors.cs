using System.Runtime.InteropServices;
using Skywin.Perception.Uia;

namespace Skywin.Perception.Windows;

/// <summary>Monitor geometry in physical pixels.</summary>
public static partial class Monitors
{
    /// <summary>Bounds of the monitor showing most of a window (the primary monitor for 0).</summary>
    public static PixelRect Of(nint hwnd)
    {
        var monitor = hwnd == 0 ? MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY) : MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(monitor, ref info))
        {
            return default;
        }

        var r = info.rcMonitor;
        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private const uint MONITOR_DEFAULTTOPRIMARY = 1, MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public NativeMethods.RECT rcMonitor;
        public NativeMethods.RECT rcWork;
        public uint dwFlags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(long point, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
}
