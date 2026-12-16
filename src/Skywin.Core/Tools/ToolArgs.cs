using System.Globalization;
using System.Text.Json;

namespace Skywin.Core.Tools;

/// <summary>Thrown when a tool call's arguments are missing or malformed.</summary>
public sealed class ToolArgumentException(string message) : Exception(message);

/// <summary>
/// Typed access to tool arguments with validation. Streamed tool input is not validated by
/// the provider, so every read checks type and presence here.
/// </summary>
public sealed class ToolArgs
{
    private readonly JsonElement _input;

    /// <summary>Wraps a tool call's input object.</summary>
    public ToolArgs(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            throw new ToolArgumentException("arguments must be a JSON object");
        }

        if (input.TryGetProperty("__invalid_json", out _))
        {
            throw new ToolArgumentException("arguments were not valid JSON; send the call again");
        }

        _input = input;
    }

    /// <summary>True when the argument is present and not null.</summary>
    public bool Has(string name) => _input.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    /// <summary>Required string.</summary>
    public string Text(string name) => OptionalString(name) ?? throw new ToolArgumentException($"missing \"{name}\"");

    /// <summary>Optional string.</summary>
    public string? OptionalString(string name) =>
        _input.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ToolArgumentException($"\"{name}\" must be a string")
            : null;

    /// <summary>Required integer.</summary>
    public int Number(string name) => OptionalInt(name) ?? throw new ToolArgumentException($"missing \"{name}\"");

    /// <summary>Optional integer (accepts whole numbers sent as floats or strings, which some models do).</summary>
    public int? OptionalInt(string name)
    {
        if (!_input.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < int.MaxValue)
        {
            return (int)Math.Round(d);
        }

        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString()?.TrimStart('#'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
        {
            return i;
        }

        throw new ToolArgumentException($"\"{name}\" must be an integer");
    }

    /// <summary>Optional number.</summary>
    public double? OptionalDouble(string name) =>
        _input.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ValueKind == JsonValueKind.Number ? v.GetDouble() : throw new ToolArgumentException($"\"{name}\" must be a number")
            : null;

    /// <summary>Optional boolean.</summary>
    public bool Bool(string name, bool fallback = false) =>
        _input.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => fallback,
            _ => throw new ToolArgumentException($"\"{name}\" must be true or false"),
        } : fallback;
}
