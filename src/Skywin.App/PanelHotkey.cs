using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Skywin.App;

/// <summary>
/// Ctrl+Alt+Enter from anywhere: bring up the panel with the cursor in the text box, ready to type
/// a task (or, during a task, a correction).
/// </summary>
internal sealed partial class PanelHotkey : IDisposable
{
    /// <summary>The shortcut as shown to the user.</summary>
    public const string Keys = "Ctrl+Alt+Enter";

    private const int HotkeyId = 0x5358;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
    private const uint VK_RETURN = 0x0D;

    private HwndSource? _source;

    /// <summary>Raised on the UI thread when the shortcut is pressed.</summary>
    public event Action? Pressed;

    /// <summary>Registers the shortcut for <paramref name="window"/>. False if another app owns it.</summary>
    public bool Register(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd);
        _source.AddHook(WndProc);
        return RegisterHotKey(hwnd, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_RETURN);
    }

    public void Dispose()
    {
        if (_source is not null)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _source.RemoveHook(WndProc);
            _source = null;
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke();
        }

        return 0;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hwnd, int id);
}
