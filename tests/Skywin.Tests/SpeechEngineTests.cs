using System.Net;
using System.Text.Json;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Voice;
using Xunit.Abstractions;

namespace Skywin.Tests;

public class SpeechEngineChoiceTests
{
    [Theory]
    [InlineData("auto", true, true, true, "gemini")]
    [InlineData("auto", false, true, true, "whisper")]
    [InlineData("auto", false, false, true, "windows")]
    [InlineData("auto", false, false, false, "whisper")]
    [InlineData(null, true, false, false, "gemini")]
    [InlineData("Windows", true, true, true, "windows")]
    [InlineData("whisper", true, false, true, "whisper")]
    [InlineData("gemini", false, true, true, "gemini")]
    public void Auto_prefers_engines_that_need_no_download(string? setting, bool gemini, bool whisper, bool windows, string expected) =>
        Assert.Equal(expected, SpeechEngines.Choose(setting, gemini, whisper, windows));

    [Fact]
    public void Default_setting_is_auto() => Assert.Equal("auto", new SkywinSettings().SpeechEngine);

    [Fact]
    public void Wav_has_a_valid_16_bit_mono_header()
    {
        var wav = SpeechEngines.ToWav(new float[16000]);
        Assert.Equal(44 + 32000, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22)); // mono
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        Assert.Equal(32000, BitConverter.ToInt32(wav, 40));
    }
}

public class GeminiTranscriberTests
{
    [Fact]
    public async Task Sends_the_recording_as_wav_and_reads_the_transcript()
    {
        var handler = new CapturingHandler("""{"candidates":[{"content":{"parts":[{"text":"Open Notepad and\nwrite hello.\n"}]}}]}""");
        using var http = new HttpClient(handler);
        using var t = new GeminiTranscriber("test-key", "gemini-test", http);

        var text = await t.TranscribeAsync(new float[16000], default);

        Assert.Equal("Open Notepad and write hello.", text);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-test:generateContent", handler.Url);
        Assert.Equal("test-key", handler.ApiKey);
        using var body = JsonDocument.Parse(handler.Body!);
        var parts = body.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Contains("Transcribe", parts[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal("audio/wav", parts[1].GetProperty("inline_data").GetProperty("mime_type").GetString());
        Assert.Equal(44 + 32000, Convert.FromBase64String(parts[1].GetProperty("inline_data").GetProperty("data").GetString()!).Length);
        Assert.False(t.LiveUpdates);
    }

    [Fact]
    public async Task Very_short_recordings_are_not_sent()
    {
        var handler = new CapturingHandler("{}");
        using var http = new HttpClient(handler);
        using var t = new GeminiTranscriber("k", http: http);
        Assert.Equal(string.Empty, await t.TranscribeAsync(new float[1000], default));
        Assert.Null(handler.Url);
    }

    [Fact]
    public async Task Errors_carry_gemini_s_message()
    {
        var handler = new CapturingHandler("""{"error":{"code":429,"message":"Quota exceeded"}}""", HttpStatusCode.TooManyRequests);
        using var http = new HttpClient(handler);
        using var t = new GeminiTranscriber("k", http: http) { RetryDelay = TimeSpan.FromMilliseconds(10) };
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => t.TranscribeAsync(new float[16000], default));
        Assert.Contains("429", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Quota exceeded", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asks_for_minimal_thinking_and_drops_it_when_a_model_rejects_it()
    {
        var handler = new SequenceHandler(
            (HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"Request contains an invalid argument."}}"""),
            (HttpStatusCode.OK, """{"candidates":[{"content":{"parts":[{"text":"hi"}]}}]}"""),
            (HttpStatusCode.OK, """{"candidates":[{"content":{"parts":[{"text":"again"}]}}]}"""));
        using var http = new HttpClient(handler);
        using var t = new GeminiTranscriber("k", http: http);

        Assert.Equal("hi", await t.TranscribeAsync(new float[16000], default));
        Assert.Equal("again", await t.TranscribeAsync(new float[16000], default));
        Assert.Contains("minimal", handler.Bodies[0], StringComparison.Ordinal);
        Assert.DoesNotContain("thinkingConfig", handler.Bodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("thinkingConfig", handler.Bodies[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retries_once_when_gemini_is_busy()
    {
        var handler = new SequenceHandler(
            (HttpStatusCode.TooManyRequests, """{"error":{"code":429,"message":"Resource exhausted"}}"""),
            (HttpStatusCode.OK, """{"candidates":[{"content":{"parts":[{"text":"made it"}]}}]}"""));
        using var http = new HttpClient(handler);
        using var t = new GeminiTranscriber("k", http: http) { RetryDelay = TimeSpan.FromMilliseconds(10) };
        Assert.Equal("made it", await t.TranscribeAsync(new float[16000], default));
        Assert.Equal(2, handler.Bodies.Count);
    }

    [Theory]
    [InlineData("""{"candidates":[]}""", "")]
    [InlineData("""{"promptFeedback":{}}""", "")]
    [InlineData("""{"candidates":[{"content":{"parts":[{"text":"\"hello\""}]}}]}""", "hello")]
    public void Parses_empty_and_quoted_replies(string json, string expected) => Assert.Equal(expected, GeminiTranscriber.Parse(json));

    private sealed class SequenceHandler(params (HttpStatusCode Status, string Body)[] replies) : HttpMessageHandler
    {
        private int _next;

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var (status, body) = replies[Math.Min(_next++, replies.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private sealed class CapturingHandler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Url { get; private set; }

        public string? ApiKey { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri!.ToString();
            ApiKey = request.Headers.GetValues("x-goog-api-key").Single();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }
}

/// <summary>Real speech engines on speech from a Windows voice (no microphone needed).</summary>
public class SpeechEngineLoopbackTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Speech")] // needs an installed Windows voice and recognizer
    public async Task Windows_recognizer_transcribes_a_windows_voice()
    {
        if (!WindowsTranscriber.IsAvailable())
        {
            output.WriteLine("skipped: no Windows speech recognizer installed");
            return;
        }

        using var t = new WindowsTranscriber();
        var text = await t.TranscribeAsync(Speaker.Render("Open Notepad and write hello world."), default);
        output.WriteLine("Windows heard: " + text);
        Assert.Contains("notepad", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Model")] // sends audio to Gemini with the stored key
    public async Task Gemini_transcribes_a_windows_voice()
    {
        var key = ProviderFactory.GeminiKey(SkywinSettings.Load());
        if (key is null)
        {
            output.WriteLine("skipped: no Gemini key stored");
            return;
        }

        using var t = new GeminiTranscriber(key!);
        var text = await t.TranscribeAsync(Speaker.Render("Open Notepad and write hello world."), default);
        output.WriteLine("Gemini heard: " + text);
        Assert.Contains("notepad", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hello world", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Model")] // sends audio to Gemini with the stored key
    public async Task Talk_pipeline_with_gemini_hears_a_whole_sentence()
    {
        var key = ProviderFactory.GeminiKey(SkywinSettings.Load());
        if (key is null)
        {
            output.WriteLine("skipped: no Gemini key stored");
            return;
        }

        using var t = new GeminiTranscriber(key);
        var silence = new float[16000];
        float[] audio = [.. silence, .. Speaker.Render("Please open the calculator and work out twelve times eight."), .. silence];
        var partials = 0;
        using var source = new RecordedSource(audio);
        var started = DateTime.UtcNow;
        var timed = new TimedTranscriber(t);
        var text = await new Microphone(timed).ListenAsync(source, _ => partials++, null, default);
        output.WriteLine($"heard in {(DateTime.UtcNow - started).TotalSeconds:F1} s (speech {audio.Length / 16000.0:F1} s, Gemini {timed.Spent.TotalSeconds:F1} s): {text}");
        Assert.Contains("calculator", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, partials); // no partial requests: one Gemini call per utterance
    }

    private sealed class TimedTranscriber(ISpeechTranscriber inner) : ISpeechTranscriber
    {
        public TimeSpan Spent { get; private set; }

        public string Name => inner.Name;

        public bool LiveUpdates => inner.LiveUpdates;

        public async Task<string> TranscribeAsync(float[] samples, CancellationToken ct)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var text = await inner.TranscribeAsync(samples, ct);
            Spent += clock.Elapsed;
            return text;
        }

        public Task<string?> TryTranscribePartialAsync(float[] samples, CancellationToken ct) => inner.TryTranscribePartialAsync(samples, ct);

        public void Dispose()
        {
        }
    }
}
