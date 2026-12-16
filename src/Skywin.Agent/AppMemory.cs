using System.Text.Json;

namespace Skywin.Agent;

/// <summary>
/// Short notes the agent keeps per app ("Export lives under File > Save a copy"), so it does not
/// rediscover the same UI every session. Stored only on this PC, one JSON file per app.
/// </summary>
public sealed class AppMemory
{
    /// <summary>Most notes kept per app (oldest dropped first).</summary>
    public const int MaxNotesPerApp = 20;

    /// <summary>Longest note kept.</summary>
    public const int MaxNoteLength = 200;

    private readonly Lock _gate = new();

    /// <summary>Creates a store in <paramref name="directory"/>.</summary>
    public AppMemory(string directory) => Directory = directory;

    /// <summary>Default location: <c>%LOCALAPPDATA%\Skywin\memory</c>.</summary>
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skywin", "memory");

    /// <summary>Folder the notes live in.</summary>
    public string Directory { get; }

    /// <summary>Notes for an app, oldest first.</summary>
    public IReadOnlyList<string> Notes(string app)
    {
        var path = PathFor(app);
        lock (_gate)
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? [] : [];
        }
    }

    /// <summary>Adds a note (deduplicated, trimmed to <see cref="MaxNoteLength"/>).</summary>
    public void Add(string app, string note)
    {
        ArgumentNullException.ThrowIfNull(note);
        note = note.Trim();
        if (note.Length == 0)
        {
            return;
        }

        if (note.Length > MaxNoteLength)
        {
            note = note[..MaxNoteLength];
        }

        lock (_gate)
        {
            var notes = Notes(app).Where(n => !n.Equals(note, StringComparison.OrdinalIgnoreCase)).ToList();
            notes.Add(note);
            if (notes.Count > MaxNotesPerApp)
            {
                notes.RemoveRange(0, notes.Count - MaxNotesPerApp);
            }

            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(PathFor(app), JsonSerializer.Serialize(notes));
        }
    }

    /// <summary>Deletes every note for every app.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (System.IO.Directory.Exists(Directory))
            {
                foreach (var f in System.IO.Directory.GetFiles(Directory, "*.json"))
                {
                    File.Delete(f);
                }
            }
        }
    }

    private string PathFor(string app)
    {
        var safe = new string(app.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return Path.Combine(Directory, (safe.Length == 0 ? "unknown" : safe) + ".json");
    }
}
