namespace Skywin.Safety;

/// <summary>Kind of low-level input event seen by the hooks.</summary>
public enum InputEventKind
{
    KeyDown,
    KeyUp,
    MouseMove,
    MouseButtonDown,
    MouseButtonUp,
    MouseWheel,
}

/// <summary>Mouse buttons that can be held down.</summary>
public enum MouseButton
{
    None,
    Left,
    Right,
    Middle,
    X1,
    X2,
}

/// <summary>
/// One keyboard or mouse event observed system-wide.
/// </summary>
/// <param name="Kind">What happened.</param>
/// <param name="VirtualKey">Virtual-key code for keyboard events, 0 otherwise.</param>
/// <param name="Button">Button for mouse button events, <see cref="MouseButton.None"/> otherwise.</param>
/// <param name="X">Cursor X in screen pixels (mouse events).</param>
/// <param name="Y">Cursor Y in screen pixels (mouse events).</param>
/// <param name="TimestampMs">Event time in milliseconds (system tick count from the hook).</param>
/// <param name="IsInjected">True when the event came from SendInput or similar, not a physical device.</param>
/// <param name="ExtraInfo">The dwExtraInfo value attached to the event.</param>
public readonly record struct InputEvent(
    InputEventKind Kind,
    int VirtualKey,
    MouseButton Button,
    int X,
    int Y,
    long TimestampMs,
    bool IsInjected,
    nuint ExtraInfo)
{
    /// <summary>
    /// True when Skywin itself produced this event. Anything else (a physical device,
    /// an on-screen keyboard, a remote-control tool) counts as the human.
    /// </summary>
    public bool FromAgent => IsInjected && ExtraInfo == InputSignature.AgentTag;
}

/// <summary>The tag Skywin puts in dwExtraInfo of every event it injects.</summary>
public static class InputSignature
{
    /// <summary>"SKYW" in ASCII.</summary>
    public const nuint AgentTag = 0x534B5957;
}

/// <summary>Virtual-key codes Skywin cares about.</summary>
public static class VirtualKeys
{
    public const int Escape = 0x1B;
    public const int F24 = 0x87;
}
