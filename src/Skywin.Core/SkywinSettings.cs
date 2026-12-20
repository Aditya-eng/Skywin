using System.Text.Json;
using System.Text.Json.Serialization;

namespace Skywin.Core;

/// <summary>User settings, stored as JSON in <c>%APPDATA%\Skywin\settings.json</c>. Never holds secrets.</summary>
public sealed record SkywinSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Google's OpenAI-compatible Gemini endpoint (the default: free tier available).</summary>
    public const string GeminiBaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai";

    /// <summary>"anthropic" or "openai-compatible". Default: Gemini through its OpenAI-compatible endpoint.</summary>
    public string Provider { get; init; } = "openai-compatible";

    /// <summary>Model id.</summary>
    public string Model { get; init; } = "gemini-3.5-flash-lite";

    /// <summary>Anthropic effort: low, medium, high, xhigh, max.</summary>
    public string Effort { get; init; } = "medium";

    /// <summary>Base URL for OpenAI-compatible servers, e.g. http://localhost:11434/v1.</summary>
    public string? BaseUrl { get; init; } = GeminiBaseUrl;

    /// <summary>Send screenshots to the model when the text view is not enough.</summary>
    public bool Images { get; init; } = true;

    /// <summary>Preview actions without performing them.</summary>
    public bool DryRun { get; init; }

    /// <summary>Point and explain instead of acting.</summary>
    public bool Teaching { get; init; }

    /// <summary>Older cursor setting (instant, fast or natural); used only when <see cref="ActionSpeed"/> is not set.</summary>
    public string MouseSpeed { get; init; } = "fast";

    /// <summary>
    /// How fast Skywin acts: "deliberate" (visible cursor travel, a pause after each action),
    /// "balanced" or "fast" (no cursor travel, no preview pause). Null: derived from <see cref="MouseSpeed"/>.
    /// </summary>
    public string? ActionSpeed { get; init; }

    /// <summary>The action speed in effect: <see cref="ActionSpeed"/>, or the older mouse setting mapped onto it.</summary>
    public string EffectiveActionSpeed => ActionSpeed?.ToLowerInvariant() switch
    {
        "deliberate" or "balanced" or "fast" => ActionSpeed.ToLowerInvariant(),
        _ => MouseSpeed switch { "natural" => "deliberate", "instant" => "fast", _ => "balanced" },
    };

    /// <summary>
    /// Standing preferences sent with every task (e.g. "save files to D:\\Work", "reply in Hindi",
    /// "use Brave unless I say otherwise"). They never override the safety rules.
    /// </summary>
    public string CustomInstructions { get; init; } = string.Empty;

    /// <summary>Show Skywin's replies and answers as a card on screen (closable), not only in the panel.</summary>
    public bool ScreenReplies { get; init; } = true;

    /// <summary>Make a short step-by-step plan before acting (one extra model call) and keep the agent on it.</summary>
    public bool PlanFirst { get; init; } = true;

    /// <summary>Show the plan on screen (a corner card, and the current step on the control bar). Off: it works in the background and is listed in the panel only.</summary>
    public bool ShowPlan { get; init; }

    /// <summary>
    /// Let screen recorders (OBS, Xbox Game Bar, Snipping Tool) capture Skywin's overlay, cards and
    /// control bar. Off: Windows hides them from every capture. Skywin's own screenshots hide them either way.
    /// </summary>
    public bool RecordOverlay { get; init; }

    /// <summary>Seconds a review prompt waits before denying.</summary>
    public int ReviewTimeoutSeconds { get; init; } = 30;

    /// <summary>Apps the agent may never act in (process names, case-insensitive).</summary>
    public IReadOnlyList<string> BlockedApps { get; init; } =
    [
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane", "Keeper", "NordPass", "RoboForm",
        "CredentialUIBroker", "consent", "LogonUI", "SecHealthUI", "regedit", "mmc",
    ];

    /// <summary>Apps where every action needs review (process names).</summary>
    public IReadOnlyList<string> ReviewApps { get; init; } = [];

    /// <summary>Voice input on (Ctrl+Alt+Space and the mic button). The mic opens only when you press one.</summary>
    public bool Voice { get; init; } = true;

    /// <summary>
    /// Speak replies out loud: step-mode tasks started by voice, and Gemini's voice in live mode.
    /// Off (the default): replies are only shown as text.
    /// </summary>
    public bool SpeakReplies { get; init; }

    /// <summary>Whisper model for local speech-to-text: tiny.en, base.en, small.en.</summary>
    public string WhisperModel { get; init; } = "base.en";

    /// <summary>
    /// Speech recognition for push-to-talk: "auto" (Gemini when there is a Gemini key, else Whisper if
    /// already downloaded, else Windows' own recognizer), "gemini", "windows" or "whisper" (local, one-time download).
    /// </summary>
    public string SpeechEngine { get; init; } = "auto";

    /// <summary>Gemini Live model for live mode (streams your voice and screen; acts while you talk).</summary>
    public string LiveModel { get; init; } = "gemini-3.8-live";

    /// <summary>Video frames per second sent in live mode (frames are only sent when the screen changes, plus a keep-alive).</summary>
    public double LiveFps { get; init; } = 1;

    /// <summary>
    /// Mute the microphone while Skywin is speaking in live mode, so it does not hear itself
    /// through the speakers. Turn off with headphones to be able to interrupt it by voice.
    /// </summary>
    public bool LiveEchoGuard { get; init; } = true;

    /// <summary>
    /// Minimise the panel when you switch to another window, and when it covers something
    /// Skywin is about to click. The on-screen banner still shows while Skywin is in control.
    /// </summary>
    public bool AutoMinimize { get; init; } = true;

    /// <summary>
    /// Longest time one screen read may take, retries included, before Skywin falls back to a
    /// screenshot. Slow or busy apps get more time automatically up to this limit.
    /// </summary>
    public int ScreenReadSeconds { get; init; } = 60;

    /// <summary>Default file location.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skywin", "settings.json");

    /// <summary>Loads settings, or defaults when the file is missing or unreadable.</summary>
    public static SkywinSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SkywinSettings>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    /// <summary>Saves settings.</summary>
    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }
}
