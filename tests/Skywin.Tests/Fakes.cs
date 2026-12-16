using Skywin.Core;
using Skywin.Safety;

namespace Skywin.Tests;

internal sealed class FakeInputSource : IInputEventSource
{
    public event Action<InputEvent>? InputReceived;

    public void Start()
    {
    }

    public void Raise(InputEvent e) => InputReceived?.Invoke(e);

    public void Dispose()
    {
    }
}

internal sealed class FakeReleaser : IInputReleaser
{
    public List<(IReadOnlyList<int> Keys, IReadOnlyList<MouseButton> Buttons)> Calls { get; } = [];

    public void Release(IReadOnlyList<int> keys, IReadOnlyList<MouseButton> buttons) => Calls.Add((keys, buttons));
}

internal sealed class MemoryLog : IActionLog
{
    public List<(ActionKind Kind, string Name, string? Detail, string? SessionId)> Entries { get; } = [];

    public void Append(ActionKind kind, string name, string? detail = null, string? sessionId = null)
    {
        lock (Entries)
        {
            Entries.Add((kind, name, detail, sessionId));
        }
    }
}

internal static class Ev
{
    public static InputEvent HumanKey(int vk, long t = 0) =>
        new(InputEventKind.KeyDown, vk, MouseButton.None, 0, 0, t, false, 0);

    public static InputEvent HumanKeyUp(int vk, long t = 0) =>
        new(InputEventKind.KeyUp, vk, MouseButton.None, 0, 0, t, false, 0);

    public static InputEvent HumanMove(int x, int y) =>
        new(InputEventKind.MouseMove, 0, MouseButton.None, x, y, 0, false, 0);

    public static InputEvent HumanClick() =>
        new(InputEventKind.MouseButtonDown, 0, MouseButton.Left, 0, 0, 0, false, 0);

    public static InputEvent AgentKey(int vk, bool down = true, long t = 0) =>
        new(down ? InputEventKind.KeyDown : InputEventKind.KeyUp, vk, MouseButton.None, 0, 0, t, true, InputSignature.AgentTag);

    public static InputEvent AgentMove(int x, int y) =>
        new(InputEventKind.MouseMove, 0, MouseButton.None, x, y, 0, true, InputSignature.AgentTag);

    public static InputEvent AgentButton(MouseButton b, bool down = true) =>
        new(down ? InputEventKind.MouseButtonDown : InputEventKind.MouseButtonUp, 0, b, 0, 0, 0, true, InputSignature.AgentTag);

    /// <summary>Injected by some other program (on-screen keyboard, remote tool): counts as the human.</summary>
    public static InputEvent ForeignInjectedKey(int vk, long t = 0) =>
        new(InputEventKind.KeyDown, vk, MouseButton.None, 0, 0, t, true, 0);
}
