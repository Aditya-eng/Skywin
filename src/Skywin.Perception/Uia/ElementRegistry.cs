namespace Skywin.Perception.Uia;

/// <summary>
/// Hands out short, stable ids for UIA runtime ids, so "#42" means the same element
/// across snapshots within a session. Thread-safe.
/// </summary>
public sealed class ElementRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private int _next = 1;

    /// <summary>Returns the id for a runtime id, assigning a new one the first time.</summary>
    public int IdFor(int[]? runtimeId)
    {
        if (runtimeId is null || runtimeId.Length == 0)
        {
            lock (_gate)
            {
                return _next++;
            }
        }

        var key = string.Join('.', runtimeId);
        lock (_gate)
        {
            if (!_ids.TryGetValue(key, out var id))
            {
                id = _next++;
                _ids[key] = id;
            }

            return id;
        }
    }

    /// <summary>Forgets every id (call when a new session starts).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _ids.Clear();
            _next = 1;
        }
    }
}
