using System.Text.Json;
using System.Text.Json.Serialization;

namespace Skywin.Core;

/// <summary>
/// Writes the action log as JSON Lines, one file per day, in a folder the user owns
/// (by default <c>%LOCALAPPDATA%\Skywin\logs</c>). Nothing is sent anywhere.
/// </summary>
public sealed class JsonlActionLog : IActionLog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly Lock _gate = new();
    private readonly TimeProvider _time;

    /// <summary>Creates a log that writes into <paramref name="directory"/>.</summary>
    public JsonlActionLog(string directory, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = directory;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Default location: <c>%LOCALAPPDATA%\Skywin\logs</c>.</summary>
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skywin", "logs");

    /// <summary>Folder the log files live in.</summary>
    public string Directory { get; }

    /// <summary>Raised after an entry is written (on the caller's thread).</summary>
    public event Action<ActionRecord>? Appended;

    /// <inheritdoc />
    public void Append(ActionKind kind, string name, string? detail = null, string? sessionId = null)
    {
        var record = new ActionRecord(_time.GetLocalNow(), sessionId, kind, name, detail);
        var line = JsonSerializer.Serialize(record, JsonOptions);

        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.AppendAllText(FileFor(record.Timestamp), line + Environment.NewLine);
        }

        Appended?.Invoke(record);
    }

    /// <summary>Reads back every entry written on the given day.</summary>
    public IReadOnlyList<ActionRecord> ReadDay(DateOnly day)
    {
        var path = Path.Combine(Directory, FileName(day));
        lock (_gate)
        {
            if (!File.Exists(path))
            {
                return [];
            }

            return File.ReadLines(path)
                .Where(l => l.Length > 0)
                .Select(l => JsonSerializer.Deserialize<ActionRecord>(l, JsonOptions)!)
                .ToList();
        }
    }

    /// <summary>Deletes every log file Skywin wrote. Returns how many were removed.</summary>
    public int DeleteAll()
    {
        lock (_gate)
        {
            if (!System.IO.Directory.Exists(Directory))
            {
                return 0;
            }

            var files = System.IO.Directory.GetFiles(Directory, "actions-*.jsonl");
            foreach (var file in files)
            {
                File.Delete(file);
            }

            return files.Length;
        }
    }

    private string FileFor(DateTimeOffset ts) => Path.Combine(Directory, FileName(DateOnly.FromDateTime(ts.DateTime)));

    private static string FileName(DateOnly day) => $"actions-{day:yyyy-MM-dd}.jsonl";
}
