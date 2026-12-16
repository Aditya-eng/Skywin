using System.Diagnostics;
using NAudio.Wave;
using Skywin.Voice;
using Xunit.Abstractions;

namespace Skywin.Tests;

public class AudioConvertTests
{
    [Fact]
    public void Stereo_float_48k_becomes_mono_16k()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var frames = 4800; // 100 ms
        var bytes = new byte[frames * 2 * 4];
        for (var i = 0; i < frames; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 8, 4), 0.5f);
            BitConverter.TryWriteBytes(bytes.AsSpan((i * 8) + 4, 4), -0.1f);
        }

        var mono = AudioConvert.ToMono16k(bytes, format);
        Assert.Equal(1600, mono.Length);
        Assert.All(mono, s => Assert.Equal(0.2f, s, 3));
    }

    [Fact]
    public void Pcm16_is_scaled()
    {
        var format = new WaveFormat(16000, 16, 1);
        var bytes = new byte[4];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 2), (short)16384);
        BitConverter.TryWriteBytes(bytes.AsSpan(2, 2), (short)-32768);
        Assert.Equal([0.5f, -1f], AudioConvert.ToMono16k(bytes, format));
    }
}

public class EnergyVadTests
{
    private static float[] Silence(double seconds, float noise = 0.001f)
    {
        var rng = new Random(1);
        return Enumerable.Range(0, (int)(seconds * 16000)).Select(_ => (float)((rng.NextDouble() - 0.5) * 2 * noise)).ToArray();
    }

    [Fact]
    [Trait("Category", "Speech")] // needs an installed Windows voice
    public void Finds_one_utterance_in_synthesized_speech()
    {
        float[] audio = [.. Silence(1), .. Speaker.Render("Open Notepad and write hello world."), .. Silence(1.5)];
        var vad = new EnergyVad();
        var events = new List<(VadEvent Event, int Sample)>();
        for (var i = 0; i < audio.Length; i += 1600)
        {
            foreach (var e in vad.Feed(audio.AsSpan(i, Math.Min(1600, audio.Length - i))))
            {
                events.Add((e, i));
            }
        }

        Assert.Equal([VadEvent.SpeechStarted, VadEvent.SpeechEnded], events.Select(e => e.Event));
        Assert.InRange(events[0].Sample, 14400, 22400); // speech starts at 1.0 s (+ voice lead-in)
        Assert.False(vad.InSpeech);
    }

    [Fact]
    public void Steady_noise_is_not_speech()
    {
        var vad = new EnergyVad();
        Assert.Empty(vad.Feed(Silence(3, noise: 0.02f)));
    }
}

[Trait("Category", "Model")]
public class WhisperLoopbackTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Transcribes_synthesized_speech_locally()
    {
        using var whisper = new WhisperTranscriber("tiny.en");
        await whisper.EnsureModelAsync(null, default);
        var audio = Speaker.Render("Open Notepad and write hello world.");

        var clock = Stopwatch.StartNew();
        var text = await whisper.TranscribeAsync(audio, default);
        output.WriteLine($"\"{text}\" in {clock.ElapsedMilliseconds} ms for {audio.Length / 16000.0:F1} s of audio");

        Assert.Contains("notepad", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hello", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, WhisperTranscriber.Clean(" [BLANK_AUDIO] "));
    }
}

/// <summary>Plays recorded samples in real time, like a microphone would.</summary>
internal sealed class RecordedSource(float[] audio) : IAudioSource
{
    private CancellationTokenSource? _cts;

    public event Action<float[]>? Samples;

    public void StartCapture()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < audio.Length && !ct.IsCancellationRequested; i += 1600)
            {
                Samples?.Invoke(audio[i..Math.Min(i + 1600, audio.Length)]);
                await Task.Delay(100, CancellationToken.None);
            }

            // Then room silence until stopped.
            while (!ct.IsCancellationRequested)
            {
                Samples?.Invoke(new float[1600]);
                await Task.Delay(100, CancellationToken.None);
            }
        }, CancellationToken.None);
    }

    public void StopCapture() => _cts?.Cancel();

    public void Dispose() => _cts?.Dispose();
}

[Trait("Category", "Model")]
public class MicrophonePipelineTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Listens_for_one_utterance_with_partials_then_final_text()
    {
        using var whisper = new WhisperTranscriber("tiny.en");
        await whisper.EnsureModelAsync(null, default);
        var silence = new float[16000];
        float[] audio = [.. silence, .. Speaker.Render("Please open the calculator and then work out twelve times eight. Thank you very much."), .. silence];

        var partials = new List<string>();
        var startedAt = TimeSpan.Zero;
        var clock = Stopwatch.StartNew();
        using var source = new RecordedSource(audio);
        var text = await new Microphone(whisper) { PartialEvery = TimeSpan.FromMilliseconds(800) }
            .ListenAsync(source, partials.Add, () => startedAt = clock.Elapsed, default);
        output.WriteLine($"speech detected at {startedAt.TotalSeconds:F1}s; final at {clock.Elapsed.TotalSeconds:F1}s: \"{text}\"");
        foreach (var p in partials)
        {
            output.WriteLine("partial: " + p);
        }

        Assert.InRange(startedAt.TotalSeconds, 0.8, 2.0);
        Assert.Contains("calculator", text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(partials);
    }

    [Fact]
    public async Task Gives_up_when_nobody_speaks()
    {
        using var whisper = new WhisperTranscriber("tiny.en");
        using var source = new RecordedSource(new float[16000]);
        var text = await new Microphone(whisper) { StartTimeout = TimeSpan.FromSeconds(1) }.ListenAsync(source, null, null, default);
        Assert.Equal(string.Empty, text);
    }
}
