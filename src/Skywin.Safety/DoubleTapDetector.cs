namespace Skywin.Safety;

/// <summary>
/// Detects a key pressed twice within a short window (the Esc-Esc kill switch).
/// Not thread-safe; the caller serialises calls.
/// </summary>
public sealed class DoubleTapDetector
{
    private readonly long _windowMs;
    private long? _lastTap;

    /// <summary>Creates a detector that fires when two taps land within <paramref name="window"/>.</summary>
    public DoubleTapDetector(TimeSpan window)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        _windowMs = (long)window.TotalMilliseconds;
    }

    /// <summary>Records a tap. Returns true when it completes a double tap.</summary>
    public bool Tap(long timestampMs)
    {
        if (_lastTap is { } last && timestampMs - last >= 0 && timestampMs - last <= _windowMs)
        {
            _lastTap = null;
            return true;
        }

        _lastTap = timestampMs;
        return false;
    }

    /// <summary>Forgets any pending first tap.</summary>
    public void Reset() => _lastTap = null;
}
