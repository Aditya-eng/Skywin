using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Skywin.Voice;

/// <summary>
/// Plays streamed 16-bit mono PCM (e.g. a live model's spoken reply) on the default speakers,
/// converted to the device's mix format. Safe to feed from any thread.
/// </summary>
public sealed class PcmPlayer : IDisposable
{
    private readonly int _sourceRate;
    private readonly BufferedWaveProvider _buffer;
    private readonly WasapiPlayer _player;
    private readonly int _channels;

    /// <summary>Opens the default output device. <paramref name="sourceRate"/> is the rate of the PCM fed in.</summary>
    public PcmPlayer(int sourceRate = 24000)
    {
        _sourceRate = sourceRate;
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var client = device.CreateAudioClient();
        var mix = client.MixFormat;
        _channels = mix.Channels;
        var format = WaveFormat.CreateIeeeFloatWaveFormat(mix.SampleRate, mix.Channels);
        _buffer = new BufferedWaveProvider(format, TimeSpan.FromSeconds(60)) { DiscardOnBufferOverflow = true, ReadFully = true };
        _player = new WasapiPlayerBuilder().WithSharedMode().Build();
        _player.Init(_buffer);
        _player.Play();
    }

    /// <summary>Audio queued but not yet played.</summary>
    public TimeSpan Buffered => _buffer.BufferedDuration;

    /// <summary>Queues PCM for playback.</summary>
    public void Enqueue(ReadOnlySpan<byte> pcm16)
    {
        var samples = Pcm.ToFloat(pcm16);
        var resampled = AudioConvert.Resample(samples, _sourceRate, _buffer.WaveFormat.SampleRate);
        var bytes = new byte[resampled.Length * _channels * 4];
        var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        for (var i = 0; i < resampled.Length; i++)
        {
            for (var c = 0; c < _channels; c++)
            {
                span[(i * _channels) + c] = resampled[i];
            }
        }

        _buffer.AddSamples(bytes);
    }

    /// <summary>Drops everything queued (the user interrupted).</summary>
    public void Clear() => _buffer.ClearBuffer();

    /// <inheritdoc />
    public void Dispose()
    {
        _player.Stop();
        _player.Dispose();
    }
}

/// <summary>16-bit PCM helpers.</summary>
public static class Pcm
{
    /// <summary>Little-endian 16-bit samples to floats in [-1, 1].</summary>
    public static float[] ToFloat(ReadOnlySpan<byte> pcm16)
    {
        var n = pcm16.Length / 2;
        var result = new float[n];
        for (var i = 0; i < n; i++)
        {
            result[i] = (short)(pcm16[2 * i] | (pcm16[(2 * i) + 1] << 8)) / 32768f;
        }

        return result;
    }

    /// <summary>Floats in [-1, 1] to little-endian 16-bit samples (clipped).</summary>
    public static byte[] ToPcm16(ReadOnlySpan<float> samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var v = (short)Math.Clamp((int)MathF.Round(samples[i] * 32767f), short.MinValue, short.MaxValue);
            bytes[2 * i] = (byte)v;
            bytes[(2 * i) + 1] = (byte)(v >> 8);
        }

        return bytes;
    }
}
