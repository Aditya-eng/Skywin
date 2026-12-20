namespace Skywin.Agent;

/// <summary>A mark the agent wants drawn on screen.</summary>
/// <param name="Shape">circle, box, highlight, arrow, line, label or step.</param>
/// <param name="X">Left (screen pixels).</param>
/// <param name="Y">Top.</param>
/// <param name="Width">Width (0 for a point).</param>
/// <param name="Height">Height (0 for a point).</param>
/// <param name="Text">Optional label.</param>
/// <param name="Color">Colour name, or null for the default.</param>
/// <param name="To">Far end of an arrow or line: a point (size 0) or an element's bounds.</param>
public sealed record Annotation(string Shape, int X, int Y, int Width, int Height, string? Text, string? Color = null, (int X, int Y, int W, int H)? To = null);

/// <summary>Text the agent wants shown on screen in a closable card.</summary>
/// <param name="Text">What to show.</param>
/// <param name="Position">top, center, bottom or corner.</param>
/// <param name="Near">An element's bounds to sit next to, or null.</param>
/// <param name="TextColor">Requested text colour (name or #RRGGBB), or null.</param>
/// <param name="Background">Requested background colour, or null.</param>
public sealed record ScreenText(string Text, string Position = "top", (int X, int Y, int W, int H)? Near = null, string? TextColor = null, string? Background = null);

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

    /// <summary>Shows text on screen in a closable card (hosts without a screen just say it).</summary>
    void ShowText(ScreenText text) => Say(text.Text);

    /// <summary>The task's plan was made or changed (a new plan, or the next step started).</summary>
    void PlanChanged(TaskPlan plan)
    {
    }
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

    /// <summary>The plan as shown after each change (its status line).</summary>
    public List<string> Plans { get; } = [];

    /// <inheritdoc />
    public void PlanChanged(TaskPlan plan) => Plans.Add(plan.Status(200));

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
