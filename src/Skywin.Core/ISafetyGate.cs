namespace Skywin.Core;

/// <summary>How risky an action is.</summary>
public enum RiskLevel
{
    /// <summary>Run without asking.</summary>
    Safe,

    /// <summary>Show the user what will happen and wait for an explicit yes.</summary>
    NeedsReview,

    /// <summary>Never run.</summary>
    Blocked,
}

/// <summary>An action waiting for the user's decision.</summary>
/// <param name="Summary">One line, e.g. "Click "Send" in Outlook".</param>
/// <param name="Reason">Why it needs review.</param>
/// <param name="App">Process name of the target app.</param>
/// <param name="Target">Where on screen the action lands (physical pixels), so the prompt can appear right there; null when it has no place.</param>
public sealed record ReviewRequest(string Summary, string Reason, string App, (int X, int Y, int Width, int Height)? Target = null);

/// <summary>What the agent must pass through before acting. Implemented by the safety layer.</summary>
public interface ISafetyGate
{
    /// <summary>Returns while running, waits while paused, throws once stopped.</summary>
    Task CheckpointAsync(CancellationToken cancellationToken = default);

    /// <summary>Asks the user to approve a risky action. False on deny or timeout.</summary>
    Task<bool> ReviewAsync(ReviewRequest request, CancellationToken cancellationToken = default);
}
