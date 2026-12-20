using Whisper.net;
using Whisper.net.Ggml;

namespace Skywin.Voice;

/// <summary>
/// Local speech-to-text with whisper.cpp. The model file is downloaded once (on first use) into
/// <c>%LOCALAPPDATA%\Skywin\models</c>; audio never leaves the PC.
/// </summary>
public sealed class WhisperTranscriber : ISpeechTranscriber
{
    private readonly SemaphoreSlim _busy = new(1, 1);
    private WhisperFactory? _factory;

    /// <inheritdoc />
    public string Name => "Whisper on this PC";

    /// <inheritdoc />
    public bool LiveUpdates => true;

    /// <summary>Creates a transcriber for a model name: tiny.en, base.en or small.en.</summary>
    public WhisperTranscriber(string model = "base.en", string? modelDirectory = null)
    {
        Model = model;
        ModelDirectory = modelDirectory ?? DefaultModelDirectory;
    }

    /// <summary><c>%LOCALAPPDATA%\Skywin\models</c>.</summary>
    public static string DefaultModelDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skywin", "models");

    /// <summary>Model name.</summary>
    public string Model { get; }

    /// <summary>Where model files live.</summary>
    public string ModelDirectory { get; }

    /// <summary>Path of the model file.</summary>
    public string ModelPath => Path.Combine(ModelDirectory, $"ggml-{Model}.bin");

    /// <summary>True when the model file is already on disk.</summary>
    public bool IsModelPresent => File.Exists(ModelPath);

    /// <summary>True while a transcription runs (partials are skipped then, not queued).</summary>
    public bool IsBusy => _busy.CurrentCount == 0;

    /// <summary>Downloads the model if needed. Reports progress as a message.</summary>
    public async Task EnsureModelAsync(IProgress<string>? progress, CancellationToken ct)
    {
        if (IsModelPresent)
        {
            return;
        }

        var type = Model switch
        {
            "tiny.en" => GgmlType.TinyEn,
            "small.en" => GgmlType.SmallEn,
            _ => GgmlType.BaseEn,
        };
        Directory.CreateDirectory(ModelDirectory);
        progress?.Report($"Downloading the {Model} speech model (one time)…");
        var temp = ModelPath + ".part";
        await using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(type, QuantizationType.NoQuantization, ct).ConfigureAwait(false))
        await using (var file = File.Create(temp))
        {
            await source.CopyToAsync(file, ct).ConfigureAwait(false);
        }

        File.Move(temp, ModelPath, overwrite: true);
        progress?.Report("Speech model ready.");
    }

    /// <summary>Transcribes 16 kHz mono samples. Returns trimmed text ("" for silence).</summary>
    public async Task<string> TranscribeAsync(float[] samples, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(samples);
        await _busy.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _factory ??= WhisperFactory.FromPath(ModelPath);
            await using var processor = _factory.CreateBuilder()
                .WithLanguage("en")
                .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
                .WithNoContext()
                .Build();
            var parts = new List<string>();
            await foreach (var segment in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
            {
                parts.Add(segment.Text);
            }

            return Clean(string.Concat(parts));
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>Tries a partial transcription; returns null if one is already running.</summary>
    public async Task<string?> TryTranscribePartialAsync(float[] samples, CancellationToken ct) =>
        IsBusy ? null : await TranscribeAsync(samples, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public void Dispose()
    {
        _factory?.Dispose();
        _busy.Dispose();
    }

    /// <summary>Drops Whisper's non-speech markers ("[BLANK_AUDIO]", "(music)") and extra spaces.</summary>
    internal static string Clean(string text)
    {
        var cleaned = System.Text.RegularExpressions.Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*", " ");
        return string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
    }
}
