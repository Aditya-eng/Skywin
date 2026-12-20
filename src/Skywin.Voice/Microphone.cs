using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Skywin.Voice;

/// <summary>A source of 16 kHz mono samples (the microphone, or recorded audio in tests).</summary>
public interface IAudioSource : IDisposable
{
    /// <summary>Raised on a capture thread with each chunk of samples.</summary>
    event Action<float[]>? Samples;

    /// <summary>Starts delivering samples.</summary>
    void StartCapture();

    /// <summary>Stops delivering samples.</summary>
    void StopCapture();
}

/// <summary>The default Windows microphone through WASAPI shared mode.</summary>
public sealed class WasapiMicSource : IAudioSource
{
    private readonly WasapiRecorder _recorder;

    /// <summary>Opens (but does not start) the default capture device.</summary>
    public WasapiMicSource()
    {
        _recorder = new WasapiRecorderBuilder().WithSharedMode().Build();
        var format = _recorder.WaveFormat;
        _recorder.DataAvailable += (buffer, _, _, _) => Samples?.Invoke(AudioConvert.ToMono16k(buffer, format));
    }

    /// <inheritdoc />
    public event Action<float[]>? Samples;

    /// <inheritdoc />
    public void StartCapture() => _recorder.StartRecording();

    /// <inheritdoc />
    public void StopCapture() => _recorder.StopRecording();

    /// <inheritdoc />
    public void Dispose() => _recorder.Dispose();
}

/// <summary>
/// Listens for one utterance on the default microphone: starts capturing, waits for speech,
/// reports partial transcripts while the user talks, and returns the final text after they stop.
/// The microphone is open only during <see cref="ListenAsync"/>.
/// </summary>
public sealed class Microphone
{
    private readonly ISpeechTranscriber _transcriber;

    /// <summary>Creates a listener that uses <paramref name="transcriber"/>.</summary>
    public Microphone(ISpeechTranscriber transcriber) => _transcriber = transcriber;

    /// <summary>Give up if nobody speaks within this time.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Longest utterance.</summary>
    public TimeSpan MaxUtterance { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often to refresh the partial transcript while speaking.</summary>
    public TimeSpan PartialEvery { get; init; } = TimeSpan.FromMilliseconds(1200);

    /// <summary>True when Windows has a capture device.</summary>
    public static bool HasDevice()
    {
        using var devices = new MMDeviceEnumerator();
        return devices.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications) || devices.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
    }

    /// <summary>
    /// Records one utterance. <paramref name="onPartial"/> receives growing transcripts; the result is
    /// the final transcript, or empty if nothing was said.
    /// </summary>
    public async Task<string> ListenAsync(Action<string>? onPartial, Action? onSpeechStarted, CancellationToken ct)
    {
        using var source = new WasapiMicSource();
        return await ListenAsync(source, onPartial, onSpeechStarted, ct).ConfigureAwait(false);
    }

    /// <summary>Same as <see cref="ListenAsync(Action{string}?, Action?, CancellationToken)"/> on any audio source.</summary>
    public async Task<string> ListenAsync(IAudioSource capture, Action<string>? onPartial, Action? onSpeechStarted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var vad = new EnergyVad();
        var audio = new List<float>(AudioConvert.TargetRate * 10);
        var preRoll = new Queue<float>();
        var gate = new Lock();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        capture.Samples += samples =>
        {
            lock (gate)
            {
                var wasSpeaking = vad.InSpeech;
                foreach (var ev in vad.Feed(samples))
                {
                    if (ev == VadEvent.SpeechStarted)
                    {
                        audio.AddRange(preRoll);
                        started.TrySetResult();
                    }
                    else if (ev == VadEvent.SpeechEnded)
                    {
                        ended.TrySetResult();
                    }
                }

                if (vad.InSpeech || wasSpeaking || started.Task.IsCompleted)
                {
                    audio.AddRange(samples);
                }
                else
                {
                    // Keep ~300 ms before speech starts so the first syllable isn't clipped.
                    foreach (var s in samples)
                    {
                        preRoll.Enqueue(s);
                    }

                    while (preRoll.Count > AudioConvert.TargetRate * 3 / 10)
                    {
                        preRoll.Dequeue();
                    }
                }
            }
        };

        capture.StartCapture();
        try
        {
            if (await Task.WhenAny(started.Task, Task.Delay(StartTimeout, ct)).ConfigureAwait(false) != started.Task)
            {
                ct.ThrowIfCancellationRequested();
                return string.Empty;
            }

            onSpeechStarted?.Invoke();
            var deadline = DateTime.UtcNow + MaxUtterance;
            while (!ended.Task.IsCompleted && DateTime.UtcNow < deadline)
            {
                await Task.WhenAny(ended.Task, Task.Delay(PartialEvery, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!ended.Task.IsCompleted && onPartial is not null && _transcriber.LiveUpdates)
                {
                    float[] soFar;
                    lock (gate)
                    {
                        soFar = [.. audio];
                    }

                    if (await _transcriber.TryTranscribePartialAsync(soFar, ct).ConfigureAwait(false) is { Length: > 0 } partial)
                    {
                        onPartial(partial);
                    }
                }
            }
        }
        finally
        {
            capture.StopCapture();
        }

        float[] all;
        lock (gate)
        {
            all = [.. audio];
        }

        return await _transcriber.TranscribeAsync(all, ct).ConfigureAwait(false);
    }
}
