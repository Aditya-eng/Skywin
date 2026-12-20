using System.Runtime.InteropServices;
using Skywin.Perception.Uia;
using static Skywin.Perception.NativeMethods;

namespace Skywin.Perception.Capture;

/// <summary>
/// Grabs what is on screen with GDI BitBlt. Captures exactly what the user sees
/// (including overlapping windows), which is what the agent should reason about.
/// The process must be per-monitor DPI aware for coordinates to be physical pixels.
/// Windows.Graphics.Capture can replace this when continuous streaming needs it (M8).
/// </summary>
public static class ScreenCapture
{
    /// <summary>
    /// Hides Skywin's own on-screen windows from capture until the result is disposed (set by the
    /// app when its overlay is shown in recordings); null or a null result when they are hidden anyway.
    /// </summary>
    public static Func<IDisposable?>? HideOwnWindows { get; set; }

    /// <summary>
    /// Captures a screen rectangle. Skywin's own overlay, cards and buttons are left out unless
    /// <paramref name="includeOwnWindows"/> (live video, where hiding them every frame would flicker
    /// in the user's recording).
    /// </summary>
    public static Frame Capture(PixelRect rect, bool includeOwnWindows = false)
    {
        if (rect.IsEmpty)
        {
            throw new ArgumentException("Capture rectangle is empty.", nameof(rect));
        }

        using var hidden = includeOwnWindows ? null : HideOwnWindows?.Invoke();
        return Grab(rect) with { IncludesOwnWindows = includeOwnWindows };
    }

    private static unsafe Frame Grab(PixelRect rect)
    {

        var screen = GetDC(0);
        var mem = CreateCompatibleDC(screen);
        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER),
            biWidth = rect.Width,
            biHeight = -rect.Height, // negative = top-down rows
            biPlanes = 1,
            biBitCount = 32,
        };
        var dib = CreateDIBSection(screen, &header, DIB_RGB_COLORS, out var bits, 0, 0);
        try
        {
            if (dib == 0)
            {
                throw new InvalidOperationException("CreateDIBSection failed.");
            }

            var old = SelectObject(mem, dib);
            var ok = BitBlt(mem, 0, 0, rect.Width, rect.Height, screen, rect.X, rect.Y, SRCCOPY | CAPTUREBLT);
            SelectObject(mem, old);
            if (!ok)
            {
                throw new InvalidOperationException("BitBlt failed.");
            }

            var stride = rect.Width * 4;
            var pixels = new byte[stride * rect.Height];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new Frame(rect, stride, pixels);
        }
        finally
        {
            if (dib != 0)
            {
                DeleteObject(dib);
            }

            DeleteDC(mem);
            _ = ReleaseDC(0, screen);
        }
    }

    /// <summary>Visible bounds of a top-level window (without the invisible resize border).</summary>
    public static unsafe PixelRect WindowBounds(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, sizeof(RECT)) != 0 && !GetWindowRect(hwnd, out r))
        {
            return default;
        }

        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }
}
