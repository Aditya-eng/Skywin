using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Skywin.Overlay;

/// <summary>
/// Whether Skywin's on-screen windows (overlay, banner, cards, control bar, confirm prompts) show
/// up in screen recordings and screenshots taken by other apps (OBS, Xbox Game Bar, Snipping Tool).
/// Off by default: Windows leaves them out of every capture, so the agent never sees or reads
/// its own drawings. On (Settings → recordings): they are visible to recorders, and Skywin's own
/// screenshots hide them for the instant of the capture (<see cref="HideForOwnCapture"/>).
/// </summary>
public static partial class OverlayCapture
{
    private const uint WDA_NONE = 0x0, WDA_EXCLUDEFROMCAPTURE = 0x11;
    private static readonly TimeSpan InvokeLimit = TimeSpan.FromMilliseconds(500);
    private static readonly Lock Gate = new();
    private static readonly Dictionary<nint, Dispatcher> Windows = [];
    private static bool _recordable;
    private static int _hiding;

    /// <summary>True: Skywin's windows appear in screen recordings.</summary>
    public static bool Recordable
    {
        get => _recordable;
        set
        {
            lock (Gate)
            {
                if (_recordable == value)
                {
                    return;
                }

                _recordable = value;
            }

            ApplyAll();
        }
    }

    /// <summary>Windows currently tracked (tests).</summary>
    internal static int Count
    {
        get
        {
            lock (Gate)
            {
                return Windows.Count;
            }
        }
    }

    /// <summary>
    /// For Skywin's own screen captures. While recordable, hides Skywin's windows from capture until
    /// the result is disposed (a frame or two, so a recording barely notices), so the agent never
    /// sees its own banner, cards or buttons. Null when they are already hidden from capture.
    /// </summary>
    public static IDisposable? HideForOwnCapture()
    {
        lock (Gate)
        {
            if (!_recordable)
            {
                return null;
            }

            _hiding++;
        }

        ApplyAll();
        _ = DwmFlush(); // let the compositor apply it before the caller captures
        return new Restore();
    }

    /// <summary>Starts tracking a window: applies the current setting now and whenever it changes.</summary>
    internal static void Track(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
        {
            return;
        }

        lock (Gate)
        {
            Windows[hwnd] = window.Dispatcher;
        }

        Apply(hwnd, window.Dispatcher, Affinity());
        window.Closed += (_, _) =>
        {
            lock (Gate)
            {
                Windows.Remove(hwnd);
            }
        };
    }

    /// <summary>The display affinity Skywin's windows should have right now.</summary>
    internal static uint Affinity()
    {
        lock (Gate)
        {
            return _recordable && _hiding == 0 ? WDA_NONE : WDA_EXCLUDEFROMCAPTURE;
        }
    }

    private static void ApplyAll()
    {
        KeyValuePair<nint, Dispatcher>[] windows;
        lock (Gate)
        {
            windows = [.. Windows];
        }

        var affinity = Affinity();
        foreach (var (hwnd, dispatcher) in windows)
        {
            Apply(hwnd, dispatcher, affinity);
        }
    }

    // Set on the window's own thread; a busy UI thread never blocks a capture for long.
    private static void Apply(nint hwnd, Dispatcher dispatcher, uint affinity)
    {
        if (dispatcher.CheckAccess())
        {
            _ = SetWindowDisplayAffinity(hwnd, affinity);
            return;
        }

        try
        {
            dispatcher.Invoke(() => SetWindowDisplayAffinity(hwnd, affinity), DispatcherPriority.Send, CancellationToken.None, InvokeLimit);
        }
        catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
        {
            // the window's thread is shutting down
        }
    }

    private sealed class Restore : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1)
            {
                return;
            }

            lock (Gate)
            {
                _hiding--;
            }

            ApplyAll();
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmFlush();
}
