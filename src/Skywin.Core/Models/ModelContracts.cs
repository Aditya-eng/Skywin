using System.Text.Json;

namespace Skywin.Core.Models;

/// <summary>A tool the model may call. <see cref="InputSchema"/> is a JSON Schema object.</summary>
public sealed record ToolSpec(string Name, string Description, JsonElement InputSchema);

/// <summary>A tool call the model asked for.</summary>
/// <param name="Id">Provider's call id; echo it in the result.</param>
/// <param name="Name">Tool name.</param>
/// <param name="Input">Arguments as a JSON object.</param>
public sealed record ToolCall(string Id, string Name, JsonElement Input);

/// <summary>Result of running a tool, sent back to the model.</summary>
/// <param name="CallId">The <see cref="ToolCall.Id"/> this answers.</param>
/// <param name="Text">What happened, for the model.</param>
/// <param name="IsError">True when the tool failed or was refused.</param>
/// <param name="ImageJpeg">Optional screenshot taken after the action.</param>
public sealed record ToolResult(string CallId, string Text, bool IsError = false, byte[]? ImageJpeg = null);

/// <summary>Why the model stopped.</summary>
public enum StopKind
{
    /// <summary>Finished its turn.</summary>
    EndTurn,

    /// <summary>Waiting for tool results.</summary>
    ToolUse,

    /// <summary>Ran out of output tokens.</summary>
    MaxTokens,

    /// <summary>Declined the request.</summary>
    Refusal,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>Something that happened while a model turn streamed.</summary>
public abstract record ModelEvent;

/// <summary>Visible text from the model (shown in the panel; may be spoken).</summary>
public sealed record TextDelta(string Text) : ModelEvent;

/// <summary>A complete tool call, emitted as soon as its arguments finished streaming.</summary>
public sealed record ToolCallReady(ToolCall Call) : ModelEvent;

/// <summary>The turn ended.</summary>
public sealed record TurnEnded(StopKind Stop, string? Detail = null, int InputTokens = 0, int OutputTokens = 0) : ModelEvent;

/// <summary>
/// One conversation with a model. Each provider keeps history in its own wire format,
/// so details like thinking signatures survive round trips untouched.
/// </summary>
public interface IModelSession
{
    /// <summary>Adds a user turn: text plus an optional screenshot.</summary>
    void AddUser(string text, byte[]? imageJpeg = null);

    /// <summary>Adds results for every tool call of the last turn, plus optional extra text (e.g. what changed on screen).</summary>
    void AddToolResults(IReadOnlyList<ToolResult> results, string? followUpText = null);

    /// <summary>Streams the next model turn. Tool calls are emitted as soon as each one is complete.</summary>
    IAsyncEnumerable<ModelEvent> StreamTurnAsync(CancellationToken cancellationToken);
}

/// <summary>Creates model sessions.</summary>
public interface IModelProvider
{
    /// <summary>Display name, e.g. "Anthropic claude-opus-5-5".</summary>
    string Name { get; }

    /// <summary>True when the model accepts images.</summary>
    bool SupportsImages { get; }

    /// <summary>Starts a conversation with a fixed system prompt and tool set.</summary>
    IModelSession StartSession(string systemPrompt, IReadOnlyList<ToolSpec> tools);
}
