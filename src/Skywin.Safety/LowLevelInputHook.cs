using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using static Skywin.Safety.NativeMethods;

namespace Skywin.Safety;

/// <summary>
/// System-wide low-level keyboard and mouse hooks (WH_KEYBOARD_LL / WH_MOUSE_LL).
/// The hooks run on a dedicated message-loop thread and only copy each event into a
/// queue, so they return fast and Windows never drops them for timing out. A second
/// thread drains the queue and raises <see cref="InputReceived"/> in order.
/// Events are observed only; they are always passed on to the rest of the system.
/// </summary>
public sealed class LowLevelInputHook : IInputEventSource
{
    private readonly Channel<InputEvent> _queue = Channel.CreateUnbounded<InputEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    // Kept in fields so the GC never collects a delegate Windows still calls.
    private readonly LowLevelHookProc _keyboardProc;
    private readonly LowLevelHookProc _mouseProc;

    private Thread? _hookThread;
    private Task? _dispatcher;
    private uint _hookThreadId;
    private nint _keyboardHook;
    private nint _mouseHook;
    private int _started;

    /// <summary>Creates the hook; call <see cref="Start"/> to install it.</summary>
    public LowLevelInputHook()
    {
        _keyboardProc = KeyboardProc;
        _mouseProc = MouseProc;
    }

    /// <inheritdoc />
    public event Action<InputEvent>? InputReceived;

    /// <inheritdoc />
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            throw new InvalidOperationException("Hook already started.");
        }

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hookThread = new Thread(() => HookThreadMain(ready))
        {
            IsBackground = true,
            Name = "Skywin input hook",
            Priority = ThreadPriority.Highest,
        };
        _hookThread.Start();
        ready.Task.GetAwaiter().GetResult();

        _dispatcher = Task.Run(DispatchAsync);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_hookThread is null)
        {
            return;
        }

        PostThreadMessageW(_hookThreadId, WM_QUIT, 0, 0);
        _hookThread.Join(TimeSpan.FromSeconds(2));
        _hookThread = null;
        _queue.Writer.TryComplete();
        _dispatcher?.Wait(TimeSpan.FromSeconds(2));
    }

    private void HookThreadMain(TaskCompletionSource ready)
    {
        _hookThreadId = GetCurrentThreadId();
        var module = GetModuleHandleW(null);
        _keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(_keyboardProc), module, 0);
        var kbError = Marshal.GetLastPInvokeError();
        _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, Marshal.GetFunctionPointerForDelegate(_mouseProc), module, 0);
        var mouseError = Marshal.GetLastPInvokeError();

        if (_keyboardHook == 0 || _mouseHook == 0)
        {
            Unhook();
            ready.SetException(new Win32Exception(_keyboardHook == 0 ? kbError : mouseError, "Could not install input hooks."));
            return;
        }

        ready.SetResult();

        // Low-level hooks are delivered through this thread's message queue.
        while (GetMessageW(out _, 0, 0, 0) > 0)
        {
        }

        Unhook();
    }

    private void Unhook()
    {
        if (_keyboardHook != 0)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = 0;
        }

        if (_mouseHook != 0)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }
    }

    private nint KeyboardProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            var kind = (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN ? InputEventKind.KeyDown : InputEventKind.KeyUp;
            _queue.Writer.TryWrite(new InputEvent(
                kind,
                (int)data.vkCode,
                MouseButton.None,
                0,
                0,
                data.time,
                (data.flags & LLKHF_INJECTED) != 0,
                data.dwExtraInfo));
        }

        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    private nint MouseProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            var (kind, button) = ClassifyMouse((int)wParam, data.mouseData);
            _queue.Writer.TryWrite(new InputEvent(
                kind,
                0,
                button,
                data.pt.X,
                data.pt.Y,
                data.time,
                (data.flags & LLMHF_INJECTED) != 0,
                data.dwExtraInfo));
        }

        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    internal static (InputEventKind Kind, MouseButton Button) ClassifyMouse(int message, uint mouseData)
    {
        var xButton = (mouseData >> 16) == XBUTTON2 ? MouseButton.X2 : MouseButton.X1;
        return message switch
        {
            WM_LBUTTONDOWN => (InputEventKind.MouseButtonDown, MouseButton.Left),
            WM_LBUTTONUP => (InputEventKind.MouseButtonUp, MouseButton.Left),
            WM_RBUTTONDOWN => (InputEventKind.MouseButtonDown, MouseButton.Right),
            WM_RBUTTONUP => (InputEventKind.MouseButtonUp, MouseButton.Right),
            WM_MBUTTONDOWN => (InputEventKind.MouseButtonDown, MouseButton.Middle),
            WM_MBUTTONUP => (InputEventKind.MouseButtonUp, MouseButton.Middle),
            WM_XBUTTONDOWN => (InputEventKind.MouseButtonDown, xButton),
            WM_XBUTTONUP => (InputEventKind.MouseButtonUp, xButton),
            WM_MOUSEWHEEL or WM_MOUSEHWHEEL => (InputEventKind.MouseWheel, MouseButton.None),
            _ => (InputEventKind.MouseMove, MouseButton.None),
        };
    }

    private async Task DispatchAsync()
    {
        await foreach (var e in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                InputReceived?.Invoke(e);
            }
#pragma warning disable CA1031 // A faulty subscriber must not kill the safety event stream.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}
