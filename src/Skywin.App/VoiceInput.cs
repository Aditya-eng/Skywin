using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Voice;

namespace Skywin.App;

/// <summary>
/// Global push-to-talk hotkey (Ctrl+Alt+Space) plus listening state. One utterance per press:
/// the speech detector ends it when you stop talking; pressing again cancels.
/// </summary>
internal sealed partial class VoiceInput : IDisposable
{
    private const int HotkeyId = 0x5357;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
    private const uint VK_SPACE = 0x20;

    private readonly Window _window;
    private HwndSource? _source;
    private CancellationTokenSource? _listening;
    private ISpeechTranscriber? _engine;
    private string? _engineKey;
    private Speaker? _speaker;

    public VoiceInput(Window window) => _window = window;

    /// <summary>Raised when the hotkey is pressed.</summary>
    public event Action? HotkeyPressed;

    public bool IsListening => _listening is not null;

    /// <summary>Registers the hotkey. Returns false if another app owns Ctrl+Alt+Space.</summary>
    public bool RegisterHotkey()
    {
        var hwnd = new WindowInteropHelper(_window).EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd);
        _source.AddHook(WndProc);
        return RegisterHotKey(hwnd, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_SPACE);
    }

    public void UnregisterHotkey()
    {
        if (_source is not null)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _source.RemoveHook(WndProc);
            _source = null;
        }
    }

    /// <summary>Says text aloud with a Windows voice.</summary>
    public void Say(string text) => (_speaker ??= new Speaker()).Say(text);

    public void StopSpeaking() => _speaker?.Stop();

    /// <summary>Cancels the current listen, if any.</summary>
    public void Cancel() => _listening?.Cancel();

    /// <summary>
    /// Listens for one utterance with the speech engine the settings pick (see
    /// <see cref="SpeechEngines.Choose"/>). Only Whisper needs a download, and only after asking.
    /// Returns the transcript, or null when cancelled, declined or silent.
    /// </summary>
    public async Task<string?> ListenAsync(SkywinSettings settings, Action<string> status, Action<string> partial)
    {
        var whisper = new WhisperTranscriber(settings.WhisperModel);
        var geminiKey = ProviderFactory.GeminiKey(settings);
        var choice = SpeechEngines.Choose(settings.SpeechEngine, geminiKey is not null, whisper.IsModelPresent, WindowsTranscriber.IsAvailable());
        if (choice == "gemini" && geminiKey is null)
        {
            status("Gemini speech needs a Gemini API key: add one in Settings (free at aistudio.google.com).");
            whisper.Dispose();
            return null;
        }

        var geminiModel = ProviderFactory.IsGemini(settings) ? settings.Model : "gemini-3.5-flash-lite";
        var key = choice switch { "gemini" => "gemini:" + geminiModel, "whisper" => "whisper:" + settings.WhisperModel, _ => choice };
        if (_engine is null || _engineKey != key)
        {
            _engine?.Dispose();
            _engine = choice switch
            {
                "gemini" => new GeminiTranscriber(geminiKey!, geminiModel),
                "windows" => new WindowsTranscriber(),
                _ => whisper,
            };
            _engineKey = key;
        }

        if (!ReferenceEquals(_engine, whisper))
        {
            whisper.Dispose();
        }

        if (!Microphone.HasDevice())
        {
            status("No microphone found.");
            return null;
        }

        using var cts = new CancellationTokenSource();
        _listening = cts;
        try
        {
            if (_engine is WhisperTranscriber { IsModelPresent: false } local)
            {
                var size = local.Model switch { "tiny.en" => "75 MB", "small.en" => "466 MB", _ => "142 MB" };
                var ok = MessageBox.Show(
                    _window,
                    $"Whisper runs speech recognition on this PC and needs a one-time download of the {local.Model} model ({size}) from Hugging Face.\n\nDownload it now?\n\nNo download needed instead: add a free Gemini key in Settings (Speech recognition: auto or gemini), or pick \"windows\" there for Windows' built-in recognizer.",
                    "Skywin",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (ok != MessageBoxResult.Yes)
                {
                    status("Voice: no speech engine yet. Settings → Speech recognition: gemini (needs a Gemini key) or windows.");
                    return null;
                }

                await local.EnsureModelAsync(new Progress<string>(status), cts.Token).ConfigureAwait(true);
            }

            StopSpeaking();
            status($"Listening… (speak now; Ctrl+Alt+Space cancels) · {_engine.Name}");
            var mic = new Microphone(_engine);
            var text = await mic.ListenAsync(
                p => _window.Dispatcher.BeginInvoke(() => partial(p)),
                () => _window.Dispatcher.BeginInvoke(() => status("Hearing you…")),
                cts.Token).ConfigureAwait(true);
            if (text.Length == 0)
            {
                status("Didn't catch anything.");
            }
            else
            {
                status("Heard: " + text);
            }
            return text.Length == 0 ? null : text;
        }
        catch (OperationCanceledException)
        {
            status("Listening cancelled.");
            return null;
        }
        finally
        {
            _listening = null;
        }
    }

    public void Dispose()
    {
        UnregisterHotkey();
        _listening?.Cancel();
        _engine?.Dispose();
        _speaker?.Dispose();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam == HotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke();
        }

        return 0;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hwnd, int id);
}
