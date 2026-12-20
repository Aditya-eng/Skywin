namespace Skywin.Actuation;

/// <summary>
/// The three action speeds a user can pick (Settings → Action speed), and what each means for the
/// cursor and for the pauses around an action.
/// </summary>
/// <param name="Mouse">How the cursor travels.</param>
/// <param name="Preview">How long the target is highlighted before the action runs.</param>
/// <param name="After">Extra pause after each action.</param>
public sealed record ActionSpeed(MouseSpeed Mouse, TimeSpan Preview, TimeSpan After)
{
    /// <summary>The speed names, slowest first.</summary>
    public static readonly IReadOnlyList<string> Names = ["deliberate", "balanced", "fast"];

    /// <summary>Visible cursor travel, a clear preview and a pause after each step: easy to follow.</summary>
    public static ActionSpeed Deliberate { get; } = new(MouseSpeed.Natural, TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(400));

    /// <summary>Short cursor travel and a brief preview flash (the default).</summary>
    public static ActionSpeed Balanced { get; } = new(MouseSpeed.Fast, TimeSpan.FromMilliseconds(150), TimeSpan.Zero);

    /// <summary>The cursor jumps and nothing waits beyond what the app needs.</summary>
    public static ActionSpeed Fast { get; } = new(MouseSpeed.Instant, TimeSpan.Zero, TimeSpan.Zero);

    /// <summary>The speed for a name; unknown names are balanced.</summary>
    public static ActionSpeed For(string? name) => name?.ToLowerInvariant() switch
    {
        "deliberate" => Deliberate,
        "fast" => Fast,
        _ => Balanced,
    };
}
