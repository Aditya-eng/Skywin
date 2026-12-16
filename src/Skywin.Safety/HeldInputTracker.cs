namespace Skywin.Safety;

/// <summary>
/// Tracks keys and mouse buttons the agent has pressed and not yet released,
/// so a stop or pause can release them and never leave Ctrl or a mouse button stuck down.
/// Thread-safe.
/// </summary>
public sealed class HeldInputTracker
{
    private readonly Lock _gate = new();
    private readonly HashSet<int> _keys = [];
    private readonly HashSet<MouseButton> _buttons = [];

    /// <summary>Updates the held set from an event. Only agent events are tracked.</summary>
    public void Observe(in InputEvent e)
    {
        if (!e.FromAgent)
        {
            return;
        }

        lock (_gate)
        {
            switch (e.Kind)
            {
                case InputEventKind.KeyDown:
                    _keys.Add(e.VirtualKey);
                    break;
                case InputEventKind.KeyUp:
                    _keys.Remove(e.VirtualKey);
                    break;
                case InputEventKind.MouseButtonDown when e.Button != MouseButton.None:
                    _buttons.Add(e.Button);
                    break;
                case InputEventKind.MouseButtonUp:
                    _buttons.Remove(e.Button);
                    break;
            }
        }
    }

    /// <summary>Returns everything currently held and clears the set.</summary>
    public (IReadOnlyList<int> Keys, IReadOnlyList<MouseButton> Buttons) TakeAll()
    {
        lock (_gate)
        {
            var result = (_keys.ToList(), _buttons.ToList());
            _keys.Clear();
            _buttons.Clear();
            return result;
        }
    }
}
