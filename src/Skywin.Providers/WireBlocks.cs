using System.Text.Json.Nodes;
using Skywin.Core.Models;

namespace Skywin.Providers;

/// <summary>Builds Messages API content blocks in wire format.</summary>
internal static class WireBlocks
{
    public static IEnumerable<JsonObject> User(string text, byte[]? imageJpeg)
    {
        if (imageJpeg is not null)
        {
            yield return Image(imageJpeg);
        }

        yield return new JsonObject { ["type"] = "text", ["text"] = text };
    }

    public static IEnumerable<JsonObject> ToolResults(IReadOnlyList<ToolResult> results, string? followUpText)
    {
        // All results for one turn go in a single user message, as the API requires.
        foreach (var r in results)
        {
            var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = r.Text } };
            if (r.ImageJpeg is not null)
            {
                content.Add(Image(r.ImageJpeg));
            }

            var block = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = r.CallId, ["content"] = content };
            if (r.IsError)
            {
                block["is_error"] = true;
            }

            yield return block;
        }

        if (!string.IsNullOrEmpty(followUpText))
        {
            yield return new JsonObject { ["type"] = "text", ["text"] = followUpText };
        }
    }

    public static StopKind MapStop(string? stopReason) => stopReason switch
    {
        "end_turn" => StopKind.EndTurn,
        "tool_use" => StopKind.ToolUse,
        "max_tokens" => StopKind.MaxTokens,
        "refusal" => StopKind.Refusal,
        _ => StopKind.Other,
    };

    private static JsonObject Image(byte[] jpeg) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(jpeg) },
    };
}
