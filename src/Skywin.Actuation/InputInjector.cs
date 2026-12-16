using Skywin.Safety;
using static Skywin.Actuation.NativeInput;

namespace Skywin.Actuation;

/// <summary>How the cursor travels to a target.</summary>
public enum MouseSpeed
{
    /// <summary>Jump straight there.</summary>
    Instant,

    /// <summary>A few quick steps (~60 ms) so the user can follow.</summary>
    Fast,

    /// <summary>A visible glide (~250 ms).</summary>
    Natural,
}

/// <summary>
/// Synthesises mouse and keyboard input with SendInput. Every event carries
/// <see cref="InputSignature.AgentTag"/> so the safety hooks know it is the agent, not the human.
/// </summary>
public sealed class InputInjector
{
    private const int TypeChunk = 24;

    /// <summary>Cursor travel style.</summary>
    public MouseSpeed Speed { get; set; } = MouseSpeed.Fast;

    /// <summary>Moves the cursor to a screen point (physical pixels).</summary>
    public async Task MoveToAsync(int x, int y, CancellationToken ct)
    {
        var steps = Speed switch { MouseSpeed.Instant => 1, MouseSpeed.Fast => 6, _ => 20 };
        var delay = Speed switch { MouseSpeed.Instant => 0, MouseSpeed.Fast => 10, _ => 12 };
        GetCursorPos(out var from);
        for (var i = 1; i <= steps; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = i / (double)steps;
            t = t * t * (3 - (2 * t)); // ease in-out
            SendMouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, Lerp(from.X, x, t), Lerp(from.Y, y, t));
            if (delay > 0 && i < steps)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Clicks at a point.</summary>
    public async Task ClickAsync(int x, int y, string button, bool doubleClick, CancellationToken ct)
    {
        await MoveToAsync(x, y, ct).ConfigureAwait(false);
        var (down, up) = ButtonFlags(button);
        for (var i = 0; i < (doubleClick ? 2 : 1); i++)
        {
            ct.ThrowIfCancellationRequested();
            SendMouse(down, 0, 0);
            SendMouse(up, 0, 0);
        }
    }

    /// <summary>Left-drags from one point to another.</summary>
    public async Task DragAsync(int x1, int y1, int x2, int y2, CancellationToken ct)
    {
        await MoveToAsync(x1, y1, ct).ConfigureAwait(false);
        SendMouse(MOUSEEVENTF_LEFTDOWN, 0, 0);
        try
        {
            await Task.Delay(40, ct).ConfigureAwait(false);
            var old = Speed;
            Speed = MouseSpeed.Natural; // apps need intermediate moves to register a drag
            await MoveToAsync(x2, y2, ct).ConfigureAwait(false);
            Speed = old;
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
        finally
        {
            SendMouse(MOUSEEVENTF_LEFTUP, 0, 0);
        }
    }

    /// <summary>Turns the wheel over a point. Positive notches scroll down/right.</summary>
    public async Task ScrollAsync(int x, int y, int notchesDown, int notchesRight, CancellationToken ct)
    {
        await MoveToAsync(x, y, ct).ConfigureAwait(false);
        if (notchesDown != 0)
        {
            SendMouse(MOUSEEVENTF_WHEEL, 0, 0, -120 * notchesDown);
        }

        if (notchesRight != 0)
        {
            SendMouse(MOUSEEVENTF_HWHEEL, 0, 0, 120 * notchesRight);
        }
    }

    /// <summary>Presses a chord (modifiers held around the key).</summary>
    public static void PressChord(IReadOnlyList<int> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var inputs = new List<INPUT>();
        foreach (var k in keys)
        {
            inputs.Add(Key(k, up: false));
        }

        for (var i = keys.Count - 1; i >= 0; i--)
        {
            inputs.Add(Key(keys[i], up: true));
        }

        Send(inputs);
    }

    /// <summary>
    /// Types text as Unicode keystrokes. Before each chunk it checks that
    /// <paramref name="expectedWindow"/> still has focus, so text never lands in the wrong app.
    /// </summary>
    public static async Task TypeTextAsync(string text, nint expectedWindow, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var start = 0; start < text.Length; start += TypeChunk)
        {
            ct.ThrowIfCancellationRequested();
            if (expectedWindow != 0 && ForegroundRoot() != expectedWindow)
            {
                throw new InvalidOperationException("focus moved to another window while typing; stopped");
            }

            var chunk = text.AsSpan(start, Math.Min(TypeChunk, text.Length - start));
            var inputs = new List<INPUT>(chunk.Length * 2);
            foreach (var c in chunk)
            {
                if (c == '\r')
                {
                    continue;
                }

                if (c is '\n' or '\t')
                {
                    var vk = c == '\n' ? 0x0D : 0x09;
                    inputs.Add(Key(vk, up: false));
                    inputs.Add(Key(vk, up: true));
                    continue;
                }

                inputs.Add(Unicode(c, up: false));
                inputs.Add(Unicode(c, up: true));
            }

            Send(inputs);
            await Task.Delay(8, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Root of the foreground window.</summary>
    public static nint ForegroundRoot()
    {
        var h = GetForegroundWindow();
        return h == 0 ? 0 : GetAncestor(h, GA_ROOT);
    }

    /// <summary>Taps Alt (tagged) so Windows lets this process move the foreground.</summary>
    internal static void UnlockForeground() => Send([Key(0x12, up: false), Key(0x12, up: true)]);

    private static (uint Down, uint Up) ButtonFlags(string button) => button switch
    {
        "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
        "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
        _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
    };

    private static int Lerp(int a, int b, double t) => (int)Math.Round(a + ((b - a) * t));

    private static void SendMouse(uint flags, int x, int y, int data = 0)
    {
        int dx = 0, dy = 0;
        if ((flags & MOUSEEVENTF_ABSOLUTE) != 0)
        {
            var vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            var vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            var vw = Math.Max(2, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            var vh = Math.Max(2, GetSystemMetrics(SM_CYVIRTUALSCREEN));
            dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
        }

        var input = new INPUT { type = INPUT_MOUSE };
        input.u.mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = InputSignature.AgentTag };
        Send([input]);
    }

    private static INPUT Key(int vk, bool up)
    {
        var input = new INPUT { type = INPUT_KEYBOARD };
        input.u.ki = new KEYBDINPUT
        {
            wVk = (ushort)vk,
            dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (SendInputReleaser.IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0),
            dwExtraInfo = InputSignature.AgentTag,
        };
        return input;
    }

    private static INPUT Unicode(char c, bool up)
    {
        var input = new INPUT { type = INPUT_KEYBOARD };
        input.u.ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0), dwExtraInfo = InputSignature.AgentTag };
        return input;
    }

    private static unsafe void Send(List<INPUT> inputs)
    {
        if (inputs.Count == 0)
        {
            return;
        }

        var arr = inputs.ToArray();
        fixed (INPUT* p = arr)
        {
            if (SendInput((uint)arr.Length, p, sizeof(INPUT)) != arr.Length)
            {
                throw new InvalidOperationException("Windows blocked the input (a higher-privilege window may have focus)");
            }
        }
    }
}
