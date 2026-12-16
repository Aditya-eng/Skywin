using static Skywin.Safety.NativeMethods;

namespace Skywin.Safety;

/// <summary>Releases held keys and buttons with SendInput, tagged as agent input.</summary>
public sealed class SendInputReleaser : IInputReleaser
{
    /// <inheritdoc />
    public unsafe void Release(IReadOnlyList<int> keys, IReadOnlyList<MouseButton> buttons)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(buttons);

        var inputs = new INPUT[keys.Count + buttons.Count];
        var n = 0;

        foreach (var vk in keys)
        {
            inputs[n].type = INPUT_KEYBOARD;
            inputs[n].u.ki = new KEYBDINPUT
            {
                wVk = (ushort)vk,
                dwFlags = KEYEVENTF_KEYUP | (IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0),
                dwExtraInfo = InputSignature.AgentTag,
            };
            n++;
        }

        foreach (var button in buttons)
        {
            var (flags, data) = button switch
            {
                MouseButton.Left => (MOUSEEVENTF_LEFTUP, 0u),
                MouseButton.Right => (MOUSEEVENTF_RIGHTUP, 0u),
                MouseButton.Middle => (MOUSEEVENTF_MIDDLEUP, 0u),
                MouseButton.X1 => (MOUSEEVENTF_XUP, XBUTTON1),
                MouseButton.X2 => (MOUSEEVENTF_XUP, XBUTTON2),
                _ => (0u, 0u),
            };
            if (flags == 0)
            {
                continue;
            }

            inputs[n].type = INPUT_MOUSE;
            inputs[n].u.mi = new MOUSEINPUT { dwFlags = flags, mouseData = data, dwExtraInfo = InputSignature.AgentTag };
            n++;
        }

        if (n == 0)
        {
            return;
        }

        fixed (INPUT* p = inputs)
        {
            _ = SendInput((uint)n, p, sizeof(INPUT));
        }
    }

    /// <summary>True for keys that need KEYEVENTF_EXTENDEDKEY (arrows, navigation block, right Ctrl/Alt, Win).</summary>
    public static bool IsExtendedKey(int vk) => vk switch
    {
        0x21 or 0x22 or 0x23 or 0x24 => true, // PageUp, PageDown, End, Home
        0x25 or 0x26 or 0x27 or 0x28 => true, // arrows
        0x2D or 0x2E => true,                 // Insert, Delete
        0x5B or 0x5C or 0x5D => true,         // LWin, RWin, Apps
        0x6F or 0x90 => true,                 // Numpad divide, NumLock
        0xA3 or 0xA5 => true,                 // RControl, RMenu (AltGr)
        _ => false,
    };
}
