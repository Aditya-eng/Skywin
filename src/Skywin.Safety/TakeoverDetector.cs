namespace Skywin.Safety;

/// <summary>
/// Decides whether an input event means the human is taking control back.
/// Agent-produced events never count; human key presses, clicks and wheel turns
/// always count; human mouse movement counts once it exceeds a small jitter allowance.
/// Not thread-safe; the caller serialises calls.
/// </summary>
public sealed class TakeoverDetector
{
    private readonly int _jitterPx;
    private (int X, int Y)? _anchor;

    /// <summary>Creates a detector that ignores mouse drift up to <paramref name="jitterPx"/> pixels.</summary>
    public TakeoverDetector(int jitterPx = 4)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(jitterPx);
        _jitterPx = jitterPx;
    }

    /// <summary>Returns true when <paramref name="e"/> is the human taking over.</summary>
    public bool IsTakeover(in InputEvent e)
    {
        if (e.FromAgent)
        {
            // The agent moved the cursor: measure human movement from where the agent left it.
            if (e.Kind is InputEventKind.MouseMove or InputEventKind.MouseButtonDown or InputEventKind.MouseButtonUp)
            {
                _anchor = (e.X, e.Y);
            }

            return false;
        }

        switch (e.Kind)
        {
            case InputEventKind.KeyDown:
            case InputEventKind.MouseButtonDown:
            case InputEventKind.MouseWheel:
                return true;

            case InputEventKind.MouseMove:
                if (_anchor is not { } a)
                {
                    _anchor = (e.X, e.Y);
                    return false;
                }

                long dx = e.X - a.X;
                long dy = e.Y - a.Y;
                return (dx * dx) + (dy * dy) > (long)_jitterPx * _jitterPx;

            default:
                // Releasing a key or button the human held before the session resumed is not a takeover.
                return false;
        }
    }

    /// <summary>Forgets the cursor anchor (call when a session starts or resumes).</summary>
    public void Reset() => _anchor = null;
}
