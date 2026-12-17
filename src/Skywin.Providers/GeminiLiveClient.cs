using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Skywin.Core.Models;

namespace Skywin.Providers;

/// <summary>Something that happened in a live session.</summary>
public abstract record LiveEvent;

/// <summary>Spoken reply audio: 16-bit mono PCM at 24 kHz.</summary>
public sealed record LiveAudio(byte[] Pcm) : LiveEvent;

/// <summary>A piece of what the user said (server-side transcription of the mic).</summary>
public sealed record LiveUserTranscript(string Text) : LiveEvent;

/// <summary>A piece of what the model said (transcription of its audio).</summary>
public sealed record LiveModelTranscript(string Text) : LiveEvent;

/// <summary>Tool calls the model wants run, in order. It waits for the results.</summary>
public sealed record LiveToolCalls(IReadOnlyList<ToolCall> Calls) : LiveEvent;

/// <summary>The model no longer wants these calls (the user interrupted).</summary>
public sealed record LiveToolCancelled(IReadOnlyList<string> Ids) : LiveEvent;

/// <summary>The user spoke over the model: drop any queued reply audio.</summary>
public sealed record LiveInterrupted : LiveEvent;

/// <summary>The model finished a turn.</summary>
public sealed record LiveTurnComplete(int InputTokens, int OutputTokens) : LiveEvent;

/// <summary>The server will close the connection soon; reconnect with the resume handle.</summary>
public sealed record LiveGoAway(TimeSpan TimeLeft) : LiveEvent;

/// <summary>The connection closed (error text from the server, or "closed").</summary>
public sealed record LiveClosed(string Reason) : LiveEvent;

/// <summary>Settings for <see cref="GeminiLiveClient"/>.</summary>
public sealed record GeminiLiveOptions
{
    /// <summary>The public Live API endpoint.</summary>
    public static readonly Uri DefaultEndpoint = new("wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");

    /// <summary>WebSocket endpoint of the Live API.</summary>
    public Uri Endpoint { get; init; } = DefaultEndpoint;

    /// <summary>Live model id, e.g. gemini-3.8-live.</summary>
    public required string Model { get; init; }

    /// <summary>Gemini API key (sent as a header, never in the URL).</summary>
    public required string ApiKey { get; init; }

    /// <summary>System instruction.</summary>
    public required string SystemInstruction { get; init; }

    /// <summary>Tools the model may call.</summary>
    public required IReadOnlyList<ToolSpec> Tools { get; init; }

    /// <summary>Handle from an earlier connection, to continue the same conversation.</summary>
    public string? ResumeHandle { get; init; }
}

/// <summary>
/// Client for the Gemini Live API (bidirectional WebSocket): streams microphone audio, screen
/// frames and text up, and gets spoken replies, transcripts and tool calls back while it listens.
/// Sends are serialised; events arrive on <see cref="Events"/>.
/// </summary>
public sealed class GeminiLiveClient : IAsyncDisposable
{
    private readonly GeminiLiveOptions _options;
    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly Channel<LiveEvent> _events = Channel.CreateUnbounded<LiveEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private Task? _receive;

    /// <summary>Creates a client; call <see cref="ConnectAsync"/> next.</summary>
    public GeminiLiveClient(GeminiLiveOptions options) => _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>Events from the server, until the connection closes.</summary>
    public ChannelReader<LiveEvent> Events => _events.Reader;

    /// <summary>Latest handle for resuming this conversation on a new connection.</summary>
    public string? ResumeHandle { get; private set; }

    /// <summary>Connects, sends the session setup and waits until the server accepts it.</summary>
    public async Task ConnectAsync(CancellationToken ct)
    {
        _socket.Options.SetRequestHeader("x-goog-api-key", _options.ApiKey);
        await _socket.ConnectAsync(_options.Endpoint, ct).ConfigureAwait(false);
        await SendAsync(BuildSetup(_options), ct).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var first = await ReceiveJsonAsync(timeout.Token).ConfigureAwait(false);
        if (first is null)
        {
            throw new InvalidOperationException("Gemini Live closed the connection during setup: " + CloseReason());
        }

        if (!first.Value.TryGetProperty("setupComplete", out _))
        {
            throw new InvalidOperationException("Gemini Live did not accept the session: " + Short(first.Value.GetRawText()));
        }

        _receive = Task.Run(ReceiveLoopAsync, CancellationToken.None); // lives until DisposeAsync, not until ct
    }

    /// <summary>Sends 16-bit mono PCM at 16 kHz from the microphone.</summary>
    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct) =>
        SendAsync(new JsonObject { ["realtimeInput"] = new JsonObject { ["audio"] = Blob(pcm16k.Span, "audio/pcm;rate=16000") } }, ct);

    /// <summary>Sends one JPEG video frame of the screen.</summary>
    public Task SendFrameAsync(byte[] jpeg, CancellationToken ct) =>
        SendAsync(new JsonObject { ["realtimeInput"] = new JsonObject { ["video"] = Blob(jpeg, "image/jpeg") } }, ct);

    /// <summary>Sends typed text from the user.</summary>
    public Task SendTextAsync(string text, CancellationToken ct) =>
        SendAsync(new JsonObject { ["realtimeInput"] = new JsonObject { ["text"] = text } }, ct);

    /// <summary>Answers tool calls. <paramref name="names"/> maps call ids to tool names.</summary>
    public Task SendToolResultsAsync(IReadOnlyList<ToolResult> results, IReadOnlyDictionary<string, string> names, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(names);
        var responses = new JsonArray();
        foreach (var r in results)
        {
            responses.Add(new JsonObject
            {
                ["id"] = r.CallId,
                ["name"] = names.TryGetValue(r.CallId, out var n) ? n : "unknown",
                ["response"] = r.IsError ? new JsonObject { ["error"] = r.Text } : new JsonObject { ["output"] = r.Text },
            });
        }

        return SendAsync(new JsonObject { ["toolResponse"] = new JsonObject { ["functionResponses"] = responses } }, ct);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", quick.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Closing is best effort.
        }

        if (_receive is not null)
        {
            await _receive.ConfigureAwait(false);
        }

        _socket.Dispose();
        _send.Dispose();
        _cts.Dispose();
    }

    /// <summary>The setup message (public for tests).</summary>
    public static JsonObject BuildSetup(GeminiLiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var declarations = new JsonArray();
        foreach (var t in options.Tools)
        {
            declarations.Add(new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["parameters"] = GeminiSchema.Sanitize(t.InputSchema),
            });
        }

        var resumption = new JsonObject();
        if (options.ResumeHandle is { } handle)
        {
            resumption["handle"] = handle;
        }

        return new JsonObject
        {
            ["setup"] = new JsonObject
            {
                ["model"] = options.Model.StartsWith("models/", StringComparison.Ordinal) ? options.Model : "models/" + options.Model,
                ["generationConfig"] = new JsonObject { ["responseModalities"] = new JsonArray("AUDIO") },
                ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = options.SystemInstruction }) },
                ["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = declarations }),
                ["inputAudioTranscription"] = new JsonObject(),
                ["outputAudioTranscription"] = new JsonObject(),
                ["contextWindowCompression"] = new JsonObject { ["slidingWindow"] = new JsonObject() },
                ["sessionResumption"] = resumption,
            },
        };
    }

    /// <summary>Turns one server message into events (public for tests).</summary>
    public static IEnumerable<LiveEvent> Parse(JsonElement message, Action<string>? onResumeHandle = null)
    {
        if (message.TryGetProperty("toolCall", out var toolCall) && toolCall.TryGetProperty("functionCalls", out var calls))
        {
            var list = new List<ToolCall>();
            foreach (var c in calls.EnumerateArray())
            {
                var args = c.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object ? a.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
                list.Add(new ToolCall(c.TryGetProperty("id", out var id) ? id.GetString() ?? string.Empty : Guid.NewGuid().ToString("N"), c.GetProperty("name").GetString() ?? string.Empty, args));
            }

            yield return new LiveToolCalls(list);
        }

        if (message.TryGetProperty("toolCallCancellation", out var cancel) && cancel.TryGetProperty("ids", out var ids))
        {
            yield return new LiveToolCancelled(ids.EnumerateArray().Select(i => i.GetString() ?? string.Empty).ToList());
        }

        if (message.TryGetProperty("sessionResumptionUpdate", out var resume) && resume.TryGetProperty("newHandle", out var handle)
            && handle.GetString() is { Length: > 0 } h && (!resume.TryGetProperty("resumable", out var ok) || ok.ValueKind != JsonValueKind.False))
        {
            onResumeHandle?.Invoke(h);
        }

        if (message.TryGetProperty("goAway", out var goAway))
        {
            var left = goAway.TryGetProperty("timeLeft", out var tl) && tl.GetString() is { } str && double.TryParse(str.TrimEnd('s'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var secs)
                ? TimeSpan.FromSeconds(secs)
                : TimeSpan.FromSeconds(5);
            yield return new LiveGoAway(left);
        }

        if (!message.TryGetProperty("serverContent", out var content))
        {
            yield break;
        }

        if (content.TryGetProperty("interrupted", out var interrupted) && interrupted.ValueKind == JsonValueKind.True)
        {
            yield return new LiveInterrupted();
        }

        if (content.TryGetProperty("inputTranscription", out var input) && input.TryGetProperty("text", out var it) && it.GetString() is { Length: > 0 } userText)
        {
            yield return new LiveUserTranscript(userText);
        }

        if (content.TryGetProperty("outputTranscription", out var output) && output.TryGetProperty("text", out var ot) && ot.GetString() is { Length: > 0 } modelText)
        {
            yield return new LiveModelTranscript(modelText);
        }

        if (content.TryGetProperty("modelTurn", out var turn) && turn.TryGetProperty("parts", out var parts))
        {
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("inlineData", out var data) && data.TryGetProperty("data", out var b64)
                    && (data.TryGetProperty("mimeType", out var mime) ? mime.GetString() ?? string.Empty : string.Empty).StartsWith("audio/pcm", StringComparison.Ordinal))
                {
                    yield return new LiveAudio(Convert.FromBase64String(b64.GetString() ?? string.Empty));
                }
            }
        }

        if (content.TryGetProperty("turnComplete", out var done) && done.ValueKind == JsonValueKind.True)
        {
            int inTok = 0, outTok = 0;
            if (message.TryGetProperty("usageMetadata", out var usage))
            {
                inTok = usage.TryGetProperty("promptTokenCount", out var p) ? p.GetInt32() : 0;
                outTok = usage.TryGetProperty("responseTokenCount", out var r) ? r.GetInt32() : 0;
            }

            yield return new LiveTurnComplete(inTok, outTok);
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var reason = "closed";
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var message = await ReceiveJsonAsync(_cts.Token).ConfigureAwait(false);
                if (message is null)
                {
                    reason = CloseReason();
                    break;
                }

                foreach (var e in Parse(message.Value, h => ResumeHandle = h))
                {
                    _events.Writer.TryWrite(e);
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "closed";
        }
        catch (Exception ex) when (ex is WebSocketException or JsonException or FormatException)
        {
            reason = ex.Message;
        }

        _events.Writer.TryWrite(new LiveClosed(reason));
        _events.Writer.TryComplete();
    }

    private async Task<JsonElement?> ReceiveJsonAsync(CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var ms = new MemoryStream();
            while (true)
            {
                ValueWebSocketReceiveResult r;
                do
                {
                    r = await _socket.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close)
                    {
                        return null;
                    }

                    ms.Write(buffer, 0, r.Count);
                }
                while (!r.EndOfMessage);

                if (ms.Length > 0)
                {
                    using var doc = JsonDocument.Parse(ms.ToArray());
                    return doc.RootElement.Clone();
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task SendAsync(JsonNode message, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_socket.State != WebSocketState.Open)
            {
                throw new WebSocketException("the live connection is closed");
            }

            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    private string CloseReason() =>
        _socket.CloseStatusDescription is { Length: > 0 } d ? d : _socket.CloseStatus?.ToString() ?? "connection closed";

    private static JsonObject Blob(ReadOnlySpan<byte> data, string mime) => new() { ["data"] = Convert.ToBase64String(data), ["mimeType"] = mime };

    private static string Short(string s) => s.Length <= 300 ? s : s[..300] + "…";
}

/// <summary>Adapts Skywin's JSON Schemas to what Gemini function declarations accept.</summary>
public static class GeminiSchema
{
    private static readonly HashSet<string> Unsupported = new(StringComparer.Ordinal) { "additionalProperties", "$schema", "default", "examples" };

    /// <summary>Copy of the schema without keywords Gemini rejects.</summary>
    public static JsonNode Sanitize(JsonElement schema) => Clean(JsonNode.Parse(schema.GetRawText())!);

    private static JsonNode Clean(JsonNode node)
    {
        if (node is JsonObject o)
        {
            foreach (var key in o.Select(p => p.Key).ToList())
            {
                if (Unsupported.Contains(key))
                {
                    o.Remove(key);
                }
                else if (o[key] is { } child)
                {
                    Clean(child);
                }
            }
        }
        else if (node is JsonArray a)
        {
            foreach (var item in a)
            {
                if (item is not null)
                {
                    Clean(item);
                }
            }
        }

        return node;
    }
}
