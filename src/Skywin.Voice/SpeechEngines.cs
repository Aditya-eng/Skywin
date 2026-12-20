using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Skywin.Voice;

/// <summary>Turns recorded speech (16 kHz mono samples) into text.</summary>
public interface ISpeechTranscriber : IDisposable
{
    /// <summary>Shown to the user ("Gemini", "Windows speech recognition", "Whisper on this PC").</summary>
    string Name { get; }

    /// <summary>True when it is cheap enough to re-run while the user is still talking (live partial text).</summary>
    bool LiveUpdates { get; }

    /// <summary>Transcribes the samples. Returns trimmed text ("" for silence).</summary>
    Task<string> TranscribeAsync(float[] samples, CancellationToken ct);

    /// <summary>A partial transcript while the user talks, or null when not available right now.</summary>
    Task<string?> TryTranscribePartialAsync(float[] samples, CancellationToken ct);
}

/// <summary>Which speech engine push-to-talk uses.</summary>
public static class SpeechEngines
{
    /// <summary>Setting values: auto picks the best one available without a download.</summary>
    public static readonly IReadOnlyList<string> Names = ["auto", "gemini", "windows", "whisper"];

    /// <summary>
    /// The engine to use for <paramref name="setting"/>. "auto" prefers Gemini (when there is a key:
    /// accurate, any language, no download), then Whisper if its model is already downloaded, then
    /// Windows' own recognizer. It only falls back to Whisper (which needs a download) when nothing else works.
    /// </summary>
    public static string Choose(string? setting, bool hasGeminiKey, bool whisperDownloaded, bool windowsAvailable) =>
        setting?.ToLowerInvariant() switch
        {
            "gemini" or "windows" or "whisper" => setting.ToLowerInvariant(),
            _ when hasGeminiKey => "gemini",
            _ when whisperDownloaded => "whisper",
            _ when windowsAvailable => "windows",
            _ => "whisper",
        };

    /// <summary>16-bit PCM WAV bytes for 16 kHz mono samples.</summary>
    public static byte[] ToWav(ReadOnlySpan<float> samples, int rate = AudioConvert.TargetRate)
    {
        var pcm = Pcm.ToPcm16(samples);
        using var ms = new MemoryStream(44 + pcm.Length);
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8);
            w.Write(36 + pcm.Length);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(16);
            w.Write((short)1); // PCM
            w.Write((short)1); // mono
            w.Write(rate);
            w.Write(rate * 2); // byte rate
            w.Write((short)2); // block align
            w.Write((short)16); // bits per sample
            w.Write("data"u8);
            w.Write(pcm.Length);
            w.Write(pcm);
        }

        return ms.ToArray();
    }
}

/// <summary>
/// Speech-to-text with Gemini, using the same API key as Skywin's Gemini model: one request per
/// utterance, any language, nothing to download. The recording is sent to Google.
/// </summary>
public sealed class GeminiTranscriber : ISpeechTranscriber
{
    /// <summary>Google's Gemini API.</summary>
    public static readonly Uri DefaultEndpoint = new("https://generativelanguage.googleapis.com/v1beta/");

    internal const string Instruction =
        "Transcribe the speech in this audio exactly as spoken, in the language spoken. Reply with only the transcript: no quotes, labels or notes. If there is no speech, reply with nothing.";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _apiKey;
    private readonly Uri _endpoint;
    private bool _minimalThinking = true;

    /// <summary>Creates a transcriber. <paramref name="http"/> is for tests.</summary>
    public GeminiTranscriber(string apiKey, string model = "gemini-3.5-flash-lite", HttpClient? http = null, Uri? endpoint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _apiKey = apiKey;
        Model = model;
        _endpoint = endpoint ?? DefaultEndpoint;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>Wait before the one retry after a busy / rate-limited reply.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The Gemini model used.</summary>
    public string Model { get; }

    /// <inheritdoc />
    public string Name => "Gemini";

    /// <inheritdoc />
    public bool LiveUpdates => false;

    /// <inheritdoc />
    public async Task<string> TranscribeAsync(float[] samples, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length < AudioConvert.TargetRate / 5)
        {
            return string.Empty; // under 0.2 s: nothing worth sending
        }

        var body = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(
                    new JsonObject { ["text"] = Instruction },
                    new JsonObject
                    {
                        ["inline_data"] = new JsonObject
                        {
                            ["mime_type"] = "audio/wav",
                            ["data"] = Convert.ToBase64String(SpeechEngines.ToWav(samples)),
                        },
                    }),
            }),
            ["generationConfig"] = new JsonObject { ["temperature"] = 0 },
        };

        // Minimal thinking: 1.3 s instead of 3-19 s for a sentence on gemini-3.5-flash-lite. Models that
        // reject the setting get one retry without it, and it stays off for them afterwards.
        if (_minimalThinking)
        {
            body["generationConfig"]!["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = "minimal" };
        }

        var (ok, status, text) = await SendAsync(body, ct).ConfigureAwait(false);
        if (!ok && status is 429 or 500 or 503)
        {
            // Busy or a per-minute limit on the free tier: one quick retry, so Talk doesn't fail on a blip.
            await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
            (ok, status, text) = await SendAsync(body, ct).ConfigureAwait(false);
        }

        if (!ok && status == 400 && _minimalThinking)
        {
            _minimalThinking = false;
            body["generationConfig"]!.AsObject().Remove("thinkingConfig");
            (ok, status, text) = await SendAsync(body, ct).ConfigureAwait(false);
        }

        if (!ok)
        {
            throw new HttpRequestException(string.Create(CultureInfo.InvariantCulture, $"Gemini speech recognition failed ({status}): {ErrorMessage(text)}"));
        }

        return Parse(text);
    }

    private async Task<(bool Ok, int Status, string Text)> SendAsync(JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoint, $"models/{Uri.EscapeDataString(Model)}:generateContent"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-goog-api-key", _apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.IsSuccessStatusCode, (int)response.StatusCode, text);
    }

    /// <inheritdoc />
    public Task<string?> TryTranscribePartialAsync(float[] samples, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    /// <summary>The transcript in a generateContent response.</summary>
    internal static string Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0
            || !candidates[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var t))
            {
                sb.Append(t.GetString());
            }
        }

        return string.Join(' ', sb.ToString().Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim().Trim('"');
    }

    private static string ErrorMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m))
            {
                return m.GetString() ?? "unknown error";
            }
        }
        catch (JsonException)
        {
        }

        return json.Length > 200 ? json[..200] : json;
    }
}

/// <summary>
/// Speech-to-text with the recognizer built into Windows (offline, nothing to download). Less
/// accurate than Gemini or Whisper; uses the Windows display language's recognizer.
/// </summary>
public sealed class WindowsTranscriber : ISpeechTranscriber
{
    /// <summary>True when Windows has a speech recognizer installed.</summary>
    public static bool IsAvailable()
    {
        try
        {
            return System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers().Count > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public string Name => "Windows speech recognition";

    /// <inheritdoc />
    public bool LiveUpdates => false;

    /// <inheritdoc />
    public Task<string> TranscribeAsync(float[] samples, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return Task.Run(
            () =>
            {
                var recognizers = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
                if (recognizers.Count == 0)
                {
                    throw new InvalidOperationException("Windows has no speech recognizer installed (Settings → Time & language → Speech).");
                }

                var info = recognizers.FirstOrDefault(r => r.Culture.Equals(CultureInfo.CurrentUICulture)) ?? recognizers[0];
                using var engine = new System.Speech.Recognition.SpeechRecognitionEngine(info);
                engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
                using var wav = new MemoryStream(SpeechEngines.ToWav(samples));
                engine.SetInputToWaveStream(wav);
                var parts = new List<string>();
                using var finished = new ManualResetEventSlim();
                engine.SpeechRecognized += (_, e) => parts.Add(e.Result.Text);
                engine.RecognizeCompleted += (_, _) => finished.Set(); // end of the recording
                engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Multiple);
                using (ct.Register(engine.RecognizeAsyncCancel))
                {
                    finished.Wait(TimeSpan.FromSeconds(60), CancellationToken.None);
                }

                ct.ThrowIfCancellationRequested();
                return string.Join(' ', parts).Trim();
            },
            ct);
    }

    /// <inheritdoc />
    public Task<string?> TryTranscribePartialAsync(float[] samples, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
