namespace Skywin.Voice;

/// <summary>What the detector saw in one frame.</summary>
public enum VadEvent
{
    None,
    SpeechStarted,
    SpeechEnded,
}

/// <summary>
/// End-of-speech detector on 16 kHz mono audio: 30 ms frames, adaptive noise floor, speech when a
/// frame is well above the floor for a few frames, end after a stretch of quiet. Cheap and
/// dependency-free; good enough to end an utterance in a quiet room. (A neural VAD such as Silero
/// would be more robust in noise; see docs/progress.md.)
/// </summary>
public sealed class EnergyVad
{
    /// <summary>Samples per frame (30 ms at 16 kHz).</summary>
    public const int FrameSize = 480;

    private readonly List<float> _pending = [];
    private float _noiseFloor = 0.002f;
    private int _loudFrames;
    private int _quietFrames;
    private int _frames;
    private float _calibrationSum;

    /// <summary>How many times above the noise floor counts as speech.</summary>
    public float Ratio { get; init; } = 3.5f;

    /// <summary>Lowest RMS that can count as speech, whatever the floor.</summary>
    public float MinLevel { get; init; } = 0.008f;

    /// <summary>Loud frames in a row needed to start (90 ms).</summary>
    public int StartFrames { get; init; } = 3;

    /// <summary>Quiet frames in a row that end speech (840 ms: longer than a pause between sentences).</summary>
    public int EndFrames { get; init; } = 28;

    /// <summary>Frames at the start used only to measure the room's noise (240 ms).</summary>
    public int CalibrationFrames { get; init; } = 8;

    /// <summary>True between SpeechStarted and SpeechEnded.</summary>
    public bool InSpeech { get; private set; }

    /// <summary>Feeds samples; returns the events in order (usually none).</summary>
    public IReadOnlyList<VadEvent> Feed(ReadOnlySpan<float> samples)
    {
        var events = new List<VadEvent>();
        foreach (var s in samples)
        {
            _pending.Add(s);
            if (_pending.Count < FrameSize)
            {
                continue;
            }

            var e = Frame(Rms(_pending));
            _pending.Clear();
            if (e != VadEvent.None)
            {
                events.Add(e);
            }
        }

        return events;
    }

    /// <summary>Forgets all state.</summary>
    public void Reset()
    {
        _pending.Clear();
        _loudFrames = 0;
        _quietFrames = 0;
        _frames = 0;
        _calibrationSum = 0;
        InSpeech = false;
    }

    private VadEvent Frame(float rms)
    {
        if (_frames < CalibrationFrames)
        {
            // Learn the room first; nobody finishes a word in the first quarter second.
            _frames++;
            _calibrationSum += rms;
            _noiseFloor = Math.Max(_calibrationSum / _frames, 0.0005f);
            return VadEvent.None;
        }

        var loud = rms > Math.Max(_noiseFloor * Ratio, MinLevel);
        if (!InSpeech)
        {
            // Track the floor only outside speech: fast down, slow up.
            _noiseFloor = rms < _noiseFloor ? (_noiseFloor * 0.7f) + (rms * 0.3f) : (_noiseFloor * 0.98f) + (rms * 0.02f);
            _noiseFloor = Math.Max(_noiseFloor, 0.0005f);
            _loudFrames = loud ? _loudFrames + 1 : 0;
            if (_loudFrames >= StartFrames)
            {
                InSpeech = true;
                _quietFrames = 0;
                return VadEvent.SpeechStarted;
            }

            return VadEvent.None;
        }

        _quietFrames = loud ? 0 : _quietFrames + 1;
        if (_quietFrames >= EndFrames)
        {
            InSpeech = false;
            _loudFrames = 0;
            return VadEvent.SpeechEnded;
        }

        return VadEvent.None;
    }

    private static float Rms(List<float> frame)
    {
        double sum = 0;
        foreach (var s in frame)
        {
            sum += s * s;
        }

        return (float)Math.Sqrt(sum / frame.Count);
    }
}
