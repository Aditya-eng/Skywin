using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Skywin.Providers;

/// <summary>
/// Rebuilds complete content blocks from streamed Messages API events (wire format), so the
/// assistant turn can be sent back exactly as produced (thinking signatures included) and each
/// tool call can run the moment its block closes.
/// </summary>
internal sealed class ContentBlockAccumulator
{
    private readonly SortedDictionary<int, JsonObject> _blocks = [];
    private readonly Dictionary<int, StringBuilder> _partialJson = [];

    /// <summary>The stop reason from <c>message_delta</c>, once seen.</summary>
    public string? StopReason { get; private set; }

    /// <summary>Usage numbers from <c>message_start</c> / <c>message_delta</c>.</summary>
    public int InputTokens { get; private set; }

    /// <summary>Output tokens so far.</summary>
    public int OutputTokens { get; private set; }

    /// <summary>Completed blocks in order.</summary>
    public IReadOnlyList<JsonObject> Blocks => _blocks.Values.ToList();

    /// <summary>
    /// Applies one stream event. Returns visible text from a text delta, or a completed
    /// <c>tool_use</c> block when one just closed.
    /// </summary>
    public (string? Text, JsonObject? CompletedToolUse) Apply(JsonElement evt)
    {
        switch (evt.GetProperty("type").GetString())
        {
            case "message_start":
                if (evt.TryGetProperty("message", out var m) && m.TryGetProperty("usage", out var u) && u.TryGetProperty("input_tokens", out var it))
                {
                    InputTokens = it.GetInt32();
                }

                return default;

            case "content_block_start":
            {
                var index = evt.GetProperty("index").GetInt32();
                var block = JsonNode.Parse(evt.GetProperty("content_block").GetRawText())!.AsObject();
                if (block["type"]?.GetValue<string>() is "tool_use" or "server_tool_use")
                {
                    _partialJson[index] = new StringBuilder();
                }

                _blocks[index] = block;
                return default;
            }

            case "content_block_delta":
            {
                var index = evt.GetProperty("index").GetInt32();
                var delta = evt.GetProperty("delta");
                if (!_blocks.TryGetValue(index, out var block))
                {
                    return default;
                }

                switch (delta.GetProperty("type").GetString())
                {
                    case "text_delta":
                        var text = delta.GetProperty("text").GetString() ?? string.Empty;
                        block["text"] = (block["text"]?.GetValue<string>() ?? string.Empty) + text;
                        return (text, null);
                    case "thinking_delta":
                        block["thinking"] = (block["thinking"]?.GetValue<string>() ?? string.Empty) + delta.GetProperty("thinking").GetString();
                        break;
                    case "signature_delta":
                        block["signature"] = delta.GetProperty("signature").GetString();
                        break;
                    case "input_json_delta":
                        if (_partialJson.TryGetValue(index, out var sb))
                        {
                            sb.Append(delta.GetProperty("partial_json").GetString());
                        }

                        break;
                }

                return default;
            }

            case "content_block_stop":
            {
                var index = evt.GetProperty("index").GetInt32();
                if (!_blocks.TryGetValue(index, out var block) || !_partialJson.Remove(index, out var sb))
                {
                    return default;
                }

                block["input"] = ParseInput(sb.ToString());
                return block["type"]?.GetValue<string>() == "tool_use" ? (null, block) : default;
            }

            case "message_delta":
                if (evt.TryGetProperty("delta", out var md) && md.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String)
                {
                    StopReason = sr.GetString();
                }

                if (evt.TryGetProperty("usage", out var mu) && mu.TryGetProperty("output_tokens", out var ot))
                {
                    OutputTokens = ot.GetInt32();
                }

                return default;

            default:
                return default;
        }
    }

    /// <summary>
    /// Parses streamed tool input. With eager input streaming the API does not validate it,
    /// so invalid or truncated JSON becomes a marker object the executor rejects.
    /// </summary>
    internal static JsonNode ParseInput(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }

        try
        {
            return JsonNode.Parse(json) is JsonObject o ? o : new JsonObject { ["__invalid_json"] = json };
        }
        catch (JsonException)
        {
            return new JsonObject { ["__invalid_json"] = json };
        }
    }
}
