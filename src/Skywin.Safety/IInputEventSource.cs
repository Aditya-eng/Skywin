namespace Skywin.Safety;

/// <summary>A system-wide stream of keyboard and mouse events.</summary>
public interface IInputEventSource : IDisposable
{
    /// <summary>Raised for each event, in order, on a background thread.</summary>
    event Action<InputEvent>? InputReceived;

    /// <summary>Starts listening. Throws if the hooks cannot be installed.</summary>
    void Start();
}

/// <summary>Releases keys and mouse buttons the agent left held down.</summary>
public interface IInputReleaser
{
    /// <summary>Sends key-up / button-up for each item. Must not throw.</summary>
    void Release(IReadOnlyList<int> keys, IReadOnlyList<MouseButton> buttons);
}
