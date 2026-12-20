using Skywin.Agent;
using Skywin.Voice;

namespace Skywin.App;

/// <summary>Live-mode audio: the default microphone in, the default speakers out.</summary>
internal sealed class LiveAudio : ILiveAudio
{
    private readonly WasapiMicSource _mic = new();
    private readonly PcmPlayer _player = new(24000);

    public LiveAudio() => _mic.Samples += s => MicSamples?.Invoke(s);

    public event Action<float[]>? MicSamples;

    public TimeSpan PlaybackBuffered => _player.Buffered;

    /// <summary>Replies are not played (Settings → Speak replies off): the text is shown instead.</summary>
    public bool Muted { get; init; }

    public void Start() => _mic.StartCapture();

    public void Play(byte[] pcm24k)
    {
        if (!Muted)
        {
            _player.Enqueue(pcm24k);
        }
    }

    public void ClearPlayback() => _player.Clear();

    public void Dispose()
    {
        try
        {
            _mic.StopCapture();
        }
        catch (InvalidOperationException)
        {
            // never started
        }

        _mic.Dispose();
        _player.Dispose();
    }
}
