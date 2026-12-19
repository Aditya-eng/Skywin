using System.Diagnostics;
using Skywin.Perception.Windows;
using static Skywin.Actuation.NativeInput;

namespace Skywin.Actuation;

/// <summary>Brings windows forward, closes them, and starts apps.</summary>
public static class WindowControl
{
    /// <summary>Finds a window by title or process-name substring (front-most match wins).</summary>
    public static WindowInfo? Find(string query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var windows = WindowList.Visible();
        return windows.FirstOrDefault(w => w.ProcessName.Equals(query, StringComparison.OrdinalIgnoreCase))
            ?? windows.FirstOrDefault(w => w.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            ?? windows.FirstOrDefault(w => w.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Makes a window the foreground window. Returns true when it is.</summary>
    /// <summary>
    /// Waits until a new browser window shows a page title (not "New Tab" or blank), up to the
    /// limit, so the first look at the page sees the page and not an empty tab.
    /// </summary>
    public static async Task<string> WaitForPageTitleAsync(nint hwnd, string title, TimeSpan limit, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < limit && (title.Length == 0 || title.StartsWith("New Tab", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || title.StartsWith("Untitled", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("http", StringComparison.OrdinalIgnoreCase) || LooksLikeAddress(title)))
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            title = Perception.Windows.WindowList.Title(hwnd);
        }

        return title;
    }

    // "youtube.com/@channel/videos - Brave": the address shown while the page loads.
    private static bool LooksLikeAddress(string title)
    {
        var first = title.Split(" - ", 2)[0];
        return !first.Contains(' ', StringComparison.Ordinal) && first.Contains('.', StringComparison.Ordinal) && (first.Contains('/', StringComparison.Ordinal) || first.EndsWith(".com", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<bool> FocusAsync(nint hwnd, CancellationToken ct)
    {
        if (InputInjector.ForegroundRoot() == hwnd)
        {
            return true;
        }

        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            // The Alt tap lets this process take the foreground; it is dropped when an elevated window
            // has focus, in which case SetForegroundWindow alone may still succeed.
            if (!Elevation.IsAboveUs(InputInjector.ForegroundRoot()))
            {
                try
                {
                    InputInjector.UnlockForeground();
                }
                catch (InvalidOperationException)
                {
                    // Input refused (secure desktop, sandboxed caller): SetForegroundWindow may still work.
                }
            }

            SetForegroundWindow(hwnd);
            await Task.Delay(60, ct).ConfigureAwait(false);
            if (InputInjector.ForegroundRoot() == hwnd)
            {
                return true;
            }
        }

        // Last resort when a window we may not send input to (e.g. an elevated helper) holds the
        // foreground: restoring a minimized window activates it without needing an input event.
        ShowWindow(hwnd, SW_MINIMIZE);
        ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
        await Task.Delay(120, ct).ConfigureAwait(false);
        return InputInjector.ForegroundRoot() == hwnd;
    }

    /// <summary>Asks a window to close (the app may prompt to save).</summary>
    public static void Close(nint hwnd) => PostMessageW(hwnd, WM_CLOSE, 0, 0);

    /// <summary>
    /// Splits what the model asked to start into a program and its arguments:
    /// <c>chrome --profile-directory="Profile 1"</c> becomes <c>chrome</c> + the rest.
    /// An existing path or a URL stays whole, even with spaces in it.
    /// </summary>
    public static (string File, string Arguments) SplitCommand(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var t = target.Trim();
        if (t.Length == 0 || File.Exists(t) || Directory.Exists(t) || (Uri.TryCreate(t, UriKind.Absolute, out var uri) && !uri.IsFile && !t.Contains(' ', StringComparison.Ordinal)))
        {
            return (t, string.Empty);
        }

        if (t[0] == '"')
        {
            var close = t.IndexOf('"', 1);
            return close > 1 ? (t[1..close], t[(close + 1)..].Trim()) : (t.Trim('"'), string.Empty);
        }

        // "C:\Program Files\App\app.exe --flag": the longest prefix that is a real file wins.
        for (var i = t.LastIndexOf(' '); i > 0; i = t.LastIndexOf(' ', i - 1))
        {
            if (File.Exists(t[..i]))
            {
                return (t[..i], t[(i + 1)..].Trim());
            }
        }

        var space = t.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? (t, string.Empty) : (t[..space], t[(space + 1)..].Trim());
    }

    /// <summary>
    /// Starts an app or opens a file/URL through the shell, then waits up to
    /// <paramref name="timeout"/> for a new window to appear. Returns it, or null.
    /// </summary>
    public static Task<WindowInfo?> ShellOpenAsync(string target, TimeSpan timeout, CancellationToken ct)
    {
        var (file, arguments) = SplitCommand(target);
        return ShellOpenAsync(file, arguments, timeout, ct);
    }

    /// <summary>Starts a program with arguments through the shell and waits for its new window, as above.</summary>
    public static async Task<WindowInfo?> ShellOpenAsync(string file, string arguments, TimeSpan timeout, CancellationToken ct)
    {
        var before = WindowList.Visible().Select(w => w.Handle).ToHashSet();
        using (Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true }))
        {
        }

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            var fresh = WindowList.Visible().FirstOrDefault(w => !before.Contains(w.Handle));
            if (fresh is not null)
            {
                return fresh;
            }
        }

        return null;
    }
}
