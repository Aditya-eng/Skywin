using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Skywin.Core.Models;

namespace Skywin.Agent;

/// <summary>
/// The agent's plan for one task: a few ordered steps, made before anything happens on screen,
/// and the step being worked on. Shown to the user and repeated to the model every turn so it
/// doesn't wander (open the history, a media button, another channel) on a long task.
/// </summary>
public sealed partial class TaskPlan
{
    /// <summary>Most steps kept.</summary>
    public const int MaxSteps = 10;

    /// <summary>Most characters per step.</summary>
    public const int MaxStepChars = 200;

    /// <summary>Creates a plan. Steps are trimmed, empty ones dropped, and capped.</summary>
    public TaskPlan(IEnumerable<string> steps, int current = 1)
    {
        Steps = Clean(steps);
        if (Steps.Count == 0)
        {
            throw new ArgumentException("a plan needs at least one step", nameof(steps));
        }

        Current = Math.Clamp(current, 1, Steps.Count);
    }

    /// <summary>The steps, in order.</summary>
    public IReadOnlyList<string> Steps { get; }

    /// <summary>The step being worked on (1 = first).</summary>
    public int Current { get; private set; }

    /// <summary>The text of the current step.</summary>
    public string CurrentStep => Steps[Current - 1];

    /// <summary>Moves to a step (clamped to the plan).</summary>
    public void MoveTo(int step) => Current = Math.Clamp(step, 1, Steps.Count);

    /// <summary>
    /// Reads a plan from model text: numbered lines ("1. …", "Step 2: …", "3) …") or bullets.
    /// Returns null when there are none.
    /// </summary>
    public static TaskPlan? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var numbered = new List<string>();
        var bullets = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                trimmed = "- " + trimmed[2..]; // a markdown bullet, not bold
            }

            var line = trimmed.Trim('*', '#', ' ', '\t', '\r');
            if (NumberedLine().Match(line) is { Success: true } n)
            {
                numbered.Add(n.Groups["text"].Value);
            }
            else if (BulletLine().Match(line) is { Success: true } b)
            {
                bullets.Add(b.Groups["text"].Value);
            }
        }

        var steps = Clean(numbered.Count > 0 ? numbered : bullets);
        return steps.Count == 0 ? null : new TaskPlan(steps);
    }

    /// <summary>
    /// Steps from a tool argument: a JSON array of strings, or one string with a step per line.
    /// Returns null when there are none.
    /// </summary>
    public static IReadOnlyList<string>? StepsFrom(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                var list = Clean(value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!));
                return list.Count == 0 ? null : list;
            case JsonValueKind.String:
                var text = value.GetString();
                if (Parse(text) is { } parsed)
                {
                    return parsed.Steps;
                }

                var lines = Clean((text ?? string.Empty).Split('\n'));
                return lines.Count == 0 ? null : lines;
            default:
                return null;
        }
    }

    /// <summary>The plan for the model: every step, the done ones ticked and the current one marked.</summary>
    public string Describe()
    {
        var sb = new StringBuilder("<plan>\n");
        for (var i = 0; i < Steps.Count; i++)
        {
            var mark = i + 1 < Current ? "✓" : i + 1 == Current ? "→" : " ";
            sb.Append(mark).Append(' ').Append(i + 1).Append(". ").Append(Steps[i]).Append('\n');
        }

        return sb.Append("</plan>\n").ToString();
    }

    /// <summary>The plan for people: numbered steps, the current one marked.</summary>
    public string ForUser()
    {
        var sb = new StringBuilder("Plan\n");
        for (var i = 0; i < Steps.Count; i++)
        {
            sb.Append(i + 1 == Current ? "▶ " : i + 1 < Current ? "✓ " : "   ").Append(i + 1).Append(". ").Append(Steps[i]);
            if (i < Steps.Count - 1)
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    /// <summary>One short line, e.g. "Step 2/5 · Open the newest video".</summary>
    public string Status(int maxChars = 70)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"Step {Current}/{Steps.Count} · {CurrentStep}");
        return line.Length <= maxChars ? line : line[..(maxChars - 1)] + "…";
    }

    private static List<string> Clean(IEnumerable<string> steps)
    {
        var list = new List<string>();
        foreach (var s in steps)
        {
            var step = (s ?? string.Empty).Replace("**", string.Empty, StringComparison.Ordinal).Trim();
            if (NumberedLine().Match(step) is { Success: true } numbered)
            {
                step = numbered.Groups["text"].Value.Trim(); // "1. Open it" sent as a step: drop the number
            }

            if (step.Length == 0)
            {
                continue;
            }

            list.Add(step.Length <= MaxStepChars ? step : step[..(MaxStepChars - 1)] + "…");
            if (list.Count == MaxSteps)
            {
                break;
            }
        }

        return list;
    }

    [GeneratedRegex(@"^(?:step\s*)?\d{1,2}\s*[.):\-]\s*(?<text>\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedLine();

    [GeneratedRegex(@"^[-•]\s+(?<text>\S.*)$")]
    private static partial Regex BulletLine();
}

/// <summary>Makes the plan for a task with one short, tool-free model call.</summary>
public static class TaskPlanner
{
    /// <summary>
    /// Asks the model for a plan. Returns null (and the task goes on without one) when the reply
    /// has no steps. Throws on cancellation; other failures are the caller's to log.
    /// </summary>
    public static async Task<(TaskPlan? Plan, int InputTokens, int OutputTokens)> MakeAsync(IModelProvider provider, string goal, string desktop, string? preferences, bool teaching, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var session = provider.StartSession(Prompts.Planner + (teaching ? Prompts.PlannerTeaching : string.Empty) + Prompts.Preferences(preferences), []);
        session.AddUser("Task from the user: " + goal + "\n" + desktop);
        var text = new StringBuilder();
        int inTok = 0, outTok = 0;
        await foreach (var ev in session.StreamTurnAsync(ct).ConfigureAwait(false))
        {
            switch (ev)
            {
                case TextDelta t:
                    text.Append(t.Text);
                    break;
                case TurnEnded e:
                    inTok += e.InputTokens;
                    outTok += e.OutputTokens;
                    break;
            }
        }

        return (TaskPlan.Parse(text.ToString()), inTok, outTok);
    }
}
