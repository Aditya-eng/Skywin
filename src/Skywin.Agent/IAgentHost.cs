namespace Skywin.Agent;

/// <summary>A mark the agent wants drawn on screen.</summary>
/// <param name="Shape">circle, box, arrow or label.</param>
/// <param name="X">Left (screen pixels).</param>
/// <param name="Y">Top.</param>
/// <param name="Width">Width (0 for a point).</param>
/// <param name="Height">Height (0 for a point).</param>
/// <param name="Text">Optional label.</param>
public sealed record Annotation(string Shape, int X, int Y, int Width, int Height, string? Text);

/// <summary>UI services the agent uses: talking to the user and drawing on screen.</summary>
public interface IAgentHost
{
    /// <summary>Streams the model's visible text as it arrives.</summary>
    void ShowModelText(string delta);

    /// <summary>Says something out loud (if voice is on) and shows it.</summary>
    void Say(string text);

    /// <summary>Asks the user and waits. Returns null if they dismiss it or the session stops.</summary>
    Task<string?> AskUserAsync(string question, CancellationToken cancellationToken);

    /// <summary>Draws a mark.</summary>
    void Annotate(Annotation annotation);

    /// <summary>Removes all marks.</summary>
    void ClearAnnotations();
}

/// <summary>A host that does nothing (tests, headless runs).</summary>
public sealed class NullAgentHost : IAgentHost
{
    /// <summary>Answer returned by <see cref="AskUserAsync"/>.</summary>
    public string? Answer { get; set; }

    /// <summary>Questions asked so far.</summary>
    public List<string> Questions { get; } = [];

    /// <summary>Annotations drawn so far.</summary>
    public List<Annotation> Annotations { get; } = [];

    /// <summary>Everything said so far.</summary>
    public List<string> Said { get; } = [];

    /// <inheritdoc />
    public void ShowModelText(string delta)
    {
    }

    /// <inheritdoc />
    public void Say(string text) => Said.Add(text);

    /// <inheritdoc />
    public Task<string?> AskUserAsync(string question, CancellationToken cancellationToken)
    {
        Questions.Add(question);
        return Task.FromResult(Answer);
    }

    /// <inheritdoc />
    public void Annotate(Annotation annotation) => Annotations.Add(annotation);

    /// <inheritdoc />
    public void ClearAnnotations() => Annotations.Clear();
}
