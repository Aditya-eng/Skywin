using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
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
    private WhisperTranscriber? _whisper;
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
    /// Listens for one utterance. Downloads the speech model first if needed (after asking).
    /// Returns the transcript, or null when cancelled, declined or silent.
    /// </summary>
    public async Task<string?> ListenAsync(string model, Action<string> status, Action<string> partial)
    {
        if (_whisper is null || _whisper.Model != model)
        {
            _whisper?.Dispose();
            _whisper = new WhisperTranscriber(model);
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
            if (!_whisper.IsModelPresent)
            {
                var size = model switch { "tiny.en" => "75 MB", "small.en" => "466 MB", _ => "142 MB" };
                var ok = MessageBox.Show(_window, $"Voice input runs speech recognition on this PC. It needs a one-time download of the {model} model ({size}) from Hugging Face.\n\nDownload it now?", "Skywin", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ok != MessageBoxResult.Yes)
                {
                    return null;
                }

                await _whisper.EnsureModelAsync(new Progress<string>(status), cts.Token).ConfigureAwait(true);
            }

            StopSpeaking();
            status("Listening… (speak now; Ctrl+Alt+Space cancels)");
            var mic = new Microphone(_whisper);
            var text = await mic.ListenAsync(
                p => _window.Dispatcher.BeginInvoke(() => partial(p)),
                () => _window.Dispatcher.BeginInvoke(() => status("Hearing you…")),
                cts.Token).ConfigureAwait(true);
            status(text.Length == 0 ? "Didn't catch anything." : "Heard: " + text);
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
        _whisper?.Dispose();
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
