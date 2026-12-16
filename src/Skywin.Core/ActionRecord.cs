namespace Skywin.Core;

/// <summary>What kind of entry an <see cref="ActionRecord"/> is.</summary>
public enum ActionKind
{
    /// <summary>A session started, paused, resumed or ended.</summary>
    Session,

    /// <summary>The agent ran a tool (click, type, ...).</summary>
    Tool,

    /// <summary>A safety mechanism fired (kill switch, human override, review gate).</summary>
    Safety,

    /// <summary>Something the user did through the Skywin UI.</summary>
    User,
}

/// <summary>One line of the local action log.</summary>
/// <param name="Timestamp">When it happened.</param>
/// <param name="SessionId">Session it belongs to, or null outside a session.</param>
/// <param name="Kind">Category of the entry.</param>
/// <param name="Name">Short machine-readable name, e.g. <c>kill_switch</c> or <c>click</c>.</param>
/// <param name="Detail">Human-readable detail. Never put secrets or typed passwords here.</param>
public sealed record ActionRecord(
    DateTimeOffset Timestamp,
    string? SessionId,
    ActionKind Kind,
    string Name,
    string? Detail = null);
