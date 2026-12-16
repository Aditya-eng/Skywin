using NAudio.Wave;

namespace Skywin.Voice;

/// <summary>Converts captured device audio to the 16 kHz mono float samples Whisper expects.</summary>
public static class AudioConvert
{
    /// <summary>Whisper's sample rate.</summary>
    public const int TargetRate = 16000;

    /// <summary>Downmixes to mono and resamples (linear interpolation; fine for speech).</summary>
    public static float[] ToMono16k(ReadOnlySpan<byte> data, WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var mono = ToMono(data, format);
        return Resample(mono, format.SampleRate, TargetRate);
    }

    /// <summary>Mono floats from 16-bit PCM or 32-bit float interleaved data.</summary>
    public static float[] ToMono(ReadOnlySpan<byte> data, WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var channels = Math.Max(1, format.Channels);
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
            || (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32);
        var bytesPerSample = format.BitsPerSample / 8;
        var frames = data.Length / (bytesPerSample * channels);
        var mono = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var offset = ((f * channels) + c) * bytesPerSample;
                sum += isFloat
                    ? BitConverter.ToSingle(data.Slice(offset, 4))
                    : bytesPerSample == 2
                        ? BitConverter.ToInt16(data.Slice(offset, 2)) / 32768f
                        : bytesPerSample == 3
                            ? ((data[offset + 2] << 24) | (data[offset + 1] << 16) | (data[offset] << 8)) / 2147483648f
                            : BitConverter.ToInt32(data.Slice(offset, 4)) / 2147483648f;
            }

            mono[f] = sum / channels;
        }

        return mono;
    }

    /// <summary>Linear resampling.</summary>
    public static float[] Resample(float[] input, int fromRate, int toRate)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (fromRate == toRate || input.Length == 0)
        {
            return input;
        }

        var outLength = (int)((long)input.Length * toRate / fromRate);
        var output = new float[outLength];
        var step = (double)fromRate / toRate;
        for (var i = 0; i < outLength; i++)
        {
            var pos = i * step;
            var i0 = (int)pos;
            var i1 = Math.Min(i0 + 1, input.Length - 1);
            var t = (float)(pos - i0);
            output[i] = (input[i0] * (1 - t)) + (input[i1] * t);
        }

        return output;
    }
}
