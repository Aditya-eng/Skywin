namespace Skywin.Core;

/// <summary>Append-only record of everything the agent and the safety layer do.</summary>
public interface IActionLog
{
    /// <summary>Adds an entry. Must be safe to call from any thread.</summary>
    void Append(ActionKind kind, string name, string? detail = null, string? sessionId = null);
}
