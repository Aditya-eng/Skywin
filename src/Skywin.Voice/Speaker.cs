using System.Speech.Synthesis;

namespace Skywin.Voice;

/// <summary>Speaks replies with the built-in Windows voices. Local; nothing is sent anywhere.</summary>
public sealed class Speaker : IDisposable
{
    private readonly SpeechSynthesizer _synth = new();

    /// <summary>Creates a speaker on the default audio output.</summary>
    public Speaker()
    {
        _synth.SetOutputToDefaultAudioDevice();
        _synth.Rate = 1;
    }

    /// <summary>Speaks text, interrupting anything still being said.</summary>
    public void Say(string text)
    {
        _synth.SpeakAsyncCancelAll();
        if (!string.IsNullOrWhiteSpace(text))
        {
            _synth.SpeakAsync(text);
        }
    }

    /// <summary>Stops speaking.</summary>
    public void Stop() => _synth.SpeakAsyncCancelAll();

    /// <summary>Renders text to 16 kHz mono samples (used to test the speech pipeline without a microphone).</summary>
    public static float[] Render(string text)
    {
        using var synth = new SpeechSynthesizer();
        using var wav = new MemoryStream();
        synth.SetOutputToAudioStream(wav, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
        synth.Speak(text);
        var bytes = wav.ToArray();
        var samples = new float[bytes.Length / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        }

        return samples;
    }

    /// <inheritdoc />
    public void Dispose() => _synth.Dispose();
}
