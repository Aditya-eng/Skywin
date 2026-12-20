// Perception benchmark. Reads every visible top-level window and prints timings and sizes.
// Prints only process names and numbers, never window titles or contents.
//
//   dotnet run -c Release --project bench/Skywin.Bench            all visible windows
//   dotnet run -c Release --project bench/Skywin.Bench -- notepad  only matching process names
//   dotnet run -c Release --project bench/Skywin.Bench -- --open "gmail=chrome.exe|--new-window https://mail.google.com" ...
//       opens each target in a new window, reads it from the moment it appears (as the agent
//       would, while it is still loading) for 12 s, prints how long reads took, then closes
//       only that window. Labels are yours; window titles and contents are never printed.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;

if (args is ["--open", .. var targets])
{
    await OpenBench.RunAsync(targets, TimeSpan.FromSeconds(12));
    return;
}

// --dump <out.txt> [window title part]: the whole accessibility tree of a window, off-screen
// parts included, one element per line (role, name, automation id, flags), for studying pages.
if (args is ["--dump", var outFile, .. var dumpRest])
{
    var match = dumpRest.Length > 0 ? dumpRest[0] : null;
    // "hwnd:123" reads a given window, even one on another virtual desktop (reading sends no input).
    var w = match is not null && match.StartsWith("hwnd:", StringComparison.Ordinal)
        ? new Skywin.Perception.Windows.WindowInfo(nint.Parse(match[5..], System.Globalization.CultureInfo.InvariantCulture), Skywin.Perception.Windows.WindowList.Title(nint.Parse(match[5..], System.Globalization.CultureInfo.InvariantCulture)), "?", 0, default)
        : Skywin.Perception.Windows.WindowList.Visible().FirstOrDefault(x => match is null || x.Title.Contains(match, StringComparison.OrdinalIgnoreCase));
    if (w is null)
    {
        Console.WriteLine("no such window");
        return;
    }

    var reader = new UiaTreeReader(new ElementRegistry(), new ReaderOptions { SkipOffscreen = false, Timeout = TimeSpan.FromSeconds(60) });
    var snap = reader.ReadWindow(w.Handle);
    using var output = new StreamWriter(outFile);
    var count = 0;
    void Write(UiNode n, int depth)
    {
        count++;
        output.WriteLine($"{new string(' ', depth)}{n.Role} \"{n.Name.ReplaceLineEndings(" ")}\"{(n.Value is { Length: > 0 } v ? $" value=\"{v.ReplaceLineEndings(" ")}\"" : string.Empty)}{(n.AutomationId is { Length: > 0 } a ? " aid=" + a : string.Empty)}{(n.State.HasFlag(UiState.Offscreen) ? " OFF" : string.Empty)} @{n.Bounds.X},{n.Bounds.Y},{n.Bounds.Width}x{n.Bounds.Height}");
        foreach (var c in n.Children)
        {
            Write(c, depth + 1);
        }
    }

    Write(snap.Root, 0);
    Console.WriteLine($"{w.ProcessName} \"{w.Title}\": {count} elements in {snap.Elapsed.TotalMilliseconds:F0} ms -> {outFile}");
    return;
}

// --invoke <hwnd> <name or aid=...> ...: presses buttons by accessibility pattern only (no mouse or
// keyboard input), e.g. in a window on another virtual desktop while the user works on theirs.
if (args is ["--invoke", var hwndText, .. var names])
{
    var hwnd = nint.Parse(hwndText, System.Globalization.CultureInfo.InvariantCulture);
    var reader = new UiaTreeReader(new ElementRegistry(), new ReaderOptions { SkipOffscreen = false, Timeout = TimeSpan.FromSeconds(60) });
    var actions = new UiaElementActions(reader);
    foreach (var name in names)
    {
        var snap = reader.ReadWindow(hwnd);
        var node = snap.Root.DescendantsAndSelf().FirstOrDefault(n => name.StartsWith("aid=", StringComparison.Ordinal)
            ? n.AutomationId == name[4..]
            : string.Equals(n.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(node is null ? $"{name}: not found" : $"{name}: #{node.Id} {node.Role} -> {actions.Invoke(node.Id) ?? "invoked"}");
        await Task.Delay(2000);
    }

    return;
}

// --count <hwnd> <word> [within]: count_text's logic on any window (read only).
if (args is ["--count", var countHwnd, var word, .. var withinRest])
{
    var reader = new UiaTreeReader(new ElementRegistry(), new ReaderOptions { SkipOffscreen = false, Timeout = TimeSpan.FromSeconds(30) });
    var snap = reader.ReadWindow(nint.Parse(countHwnd, System.Globalization.CultureInfo.InvariantCulture));
    var section = Skywin.Perception.Search.PageText.Read(snap.Root, withinRest.Length > 0 ? withinRest[0] : null);
    Console.WriteLine(section is null ? "no such section" : Skywin.Perception.Search.PageText.Describe(Skywin.Perception.Search.PageText.Count(section.Lines, word), section));
    return;
}

// --screen <hwnd>: exactly what the model is shown for a window (read only).
if (args is ["--screen", var screenHwnd])
{
    var h = nint.Parse(screenHwnd, System.Globalization.CultureInfo.InvariantCulture);
    using var obs = new Skywin.Perception.ScreenObserver();
    obs.TargetSelector = () => new Skywin.Perception.Windows.WindowInfo(h, Skywin.Perception.Windows.WindowList.Title(h), "brave", 0, Skywin.Perception.Capture.ScreenCapture.WindowBounds(h));
    var o = obs.Observe(forceFull: true);
    Console.WriteLine(o?.Text ?? "(nothing)");
    return;
}

if (args is ["--find", var query, .. var rest])
{
    var search = new Skywin.Perception.Search.ScreenSearch();
    var sw0 = Stopwatch.StartNew();
    var ui = search.FindInUi(query);
    var uiMs = sw0.ElapsedMilliseconds;
    sw0.Restart();
    var px = await search.FindInPixelsAsync(query);
    var pxMs = sw0.ElapsedMilliseconds;
    Console.WriteLine($"UI Automation search: {uiMs} ms, {ui.Count} matches; OCR search: {pxMs} ms, {px.Count} matches (OCR available: {Skywin.Perception.Search.ScreenOcr.Available})");
    foreach (var m in Skywin.Perception.Search.ScreenSearch.Rank([.. ui, .. px]).Take(rest.Length > 0 ? int.Parse(rest[0], CultureInfo.InvariantCulture) : 8))
    {
        Console.WriteLine($"  {m.Score,4} ({m.TextScore,3}) {(m.FromOcr ? "ocr" : "ui "),-4}{m.Role,-10}{m.App,-16}@{m.Bounds.X},{m.Bounds.Y} {m.Bounds.Width}x{m.Bounds.Height}  \"{(m.Text.Length > 40 ? m.Text[..40] + "…" : m.Text)}\"");
    }

    return;
}

if (args is ["--chrome-picker", var chrome])
{
    await PickerRepro.RunAsync(chrome);
    return;
}

var filter = args.Length > 0 ? args[0] : null;
var registry = new ElementRegistry();
var fast = new UiaTreeReader(registry);
var full = new UiaTreeReader(registry, new ReaderOptions { SkipOffscreen = false });
var format = new FormatOptions();

Console.WriteLine($"{"process",-22}{"elems",7}{"lines",7}{"cold ms",9}{"warm ms",9}{"all ms",9}{"~tokens",9}{"no @",7}{"cap ms",8}{"jpeg KB",9}{"~img tok",9}{"diff ms",9}");
var rows = 0;
foreach (var hwnd in Win.VisibleTopLevelWindows())
{
    var name = Win.ProcessName(hwnd);
    if (name is null || (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
    {
        continue;
    }

    try
    {
        var cold = fast.ReadWindow(hwnd);
        var warm = Enumerable.Range(0, 5).Select(_ => fast.ReadWindow(hwnd)).ToList();
        var warmMs = Median(warm.Select(s => s.Elapsed.TotalMilliseconds));
        var allMs = full.ReadWindow(hwnd).Elapsed.TotalMilliseconds;

        var text = UiTreeFormatter.Format(warm[^1], format);
        var lines = text.Count(c => c == '\n') - 1;
        var noBounds = UiTreeFormatter.Format(warm[^1], format with { IncludeBounds = false }).Length / 4;

        var sw = Stopwatch.StartNew();
        var diff = UiTreeDiff.Diff(warm[^2].Root, warm[^1].Root, format);
        var diffMs = sw.Elapsed.TotalMilliseconds;

        var bounds = ScreenCapture.WindowBounds(hwnd);
        sw.Restart();
        var frame = ScreenCapture.Capture(bounds);
        var capMs = sw.Elapsed.TotalMilliseconds;
        using var marked = SetOfMarks.Draw(frame, SetOfMarks.MarkableNodes(warm[^1].Root, bounds));
        var jpeg = SetOfMarks.EncodeJpeg(marked);

        // Rough vision-token estimate used by several providers: (w*h)/750 after scaling to <= 1568 px.
        var scale = Math.Min(1.0, 1568.0 / Math.Max(bounds.Width, bounds.Height));
        var imgTokens = (int)(bounds.Width * scale * bounds.Height * scale / 750);

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{Trim(name),-22}{cold.Count,7}{lines,7}{cold.Elapsed.TotalMilliseconds,9:F1}{warmMs,9:F1}{allMs,9:F1}{text.Length / 4,9}{noBounds,7}{capMs,8:F1}{jpeg.Length / 1024,9}{imgTokens,9}{diffMs,9:F2}{(diff.Length == 0 ? string.Empty : "  (changed while measuring)")}"));
        rows++;
    }
    catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or TimeoutException)
    {
        Console.WriteLine($"{Trim(name),-22}  failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
    }
}

Console.WriteLine(rows == 0 ? "No matching windows." : $"\n{rows} windows. cold = first read, warm = median of 5, all = without the off-screen filter, ~tokens = formatted chars / 4, no @ = same without coordinates.");

static double Median(IEnumerable<double> xs)
{
    var a = xs.Order().ToArray();
    return a[a.Length / 2];
}

static string Trim(string s) => s.Length <= 21 ? s : s[..21];

// Reproduces "launch Chrome, pick a profile, read the screen" with Skywin's own observer,
// and prints each read's time and any UI Automation error. No names or titles are printed.
internal static class PickerRepro
{
    public static async Task RunAsync(string chrome)
    {
        using var observer = new Skywin.Perception.ScreenObserver();
        var before = Win.VisibleTopLevelWindows().ToHashSet();
        using (Process.Start(new ProcessStartInfo(chrome) { UseShellExecute = true }))
        {
        }

        await Task.Delay(3000);
        var picker = Skywin.Perception.Windows.WindowList.Target();
        var obs = observer.Observe(forceFull: true);
        Console.WriteLine($"picker read: {obs?.Snapshot.Count} elements, {obs?.Snapshot.Elapsed.TotalMilliseconds:F0} ms, process {obs?.Window.ProcessName}");
        var button = obs?.Snapshot.Root.DescendantsAndSelf().FirstOrDefault(n => n.Role == "button" && n.Name.StartsWith("Open ", StringComparison.Ordinal));
        if (button is null)
        {
            Console.WriteLine("no profile button found (no picker?)");
        }
        else
        {
            var sw = Stopwatch.StartNew();
            try
            {
                observer.Actions.Invoke(button.Id);
                Console.WriteLine($"invoke returned after {sw.ElapsedMilliseconds} ms");
            }
            catch (COMException ex)
            {
                Console.WriteLine($"invoke failed after {sw.ElapsedMilliseconds} ms: 0x{ex.HResult:X8}");
            }

            // Skywin's real path: what the agent's next look returns.
            var slow = new List<string>();
            observer.SlowRead += (p, t, f) => slow.Add($"{p} {t.TotalMilliseconds:F0} ms after {f} failed attempt(s)");
            var real = Stopwatch.StartNew();
            var next = observer.Observe();
            Console.WriteLine($"agent's next read: {(next is null ? "nothing" : next.Text.Contains("view=\"unreadable\"", StringComparison.Ordinal) ? "UNREADABLE" : $"{next.Snapshot.Count} elements")} of {(next?.Window.Handle == picker?.Handle ? "the picker" : "a new window")} in {real.ElapsedMilliseconds} ms; {(slow.Count == 0 ? "no retries" : string.Join("; ", slow))}");

            var start = Stopwatch.StartNew();
            while (start.Elapsed < TimeSpan.FromSeconds(2))
            {
                var target = Skywin.Perception.Windows.WindowList.Target();
                var one = Stopwatch.StartNew();
                string result;
                try
                {
                    var snap = observer.Reader.ReadWindow(target!.Handle);
                    result = $"{snap.Count} el";
                }
                catch (COMException ex)
                {
                    result = $"ERROR 0x{ex.HResult:X8}";
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NullReferenceException)
                {
                    result = "ERROR " + ex.GetType().Name;
                }

                var which = target is null ? "none" : target.Handle == picker?.Handle ? "the picker" : before.Contains(target.Handle) ? "an older window" : "a new window";
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"t={start.Elapsed.TotalSeconds,5:F1}s read {which,-15} {target?.ProcessName,-10} {one.ElapsedMilliseconds,6} ms  {result}"));
                await Task.Delay(150);
            }
        }

        foreach (var h in Win.VisibleTopLevelWindows().Where(h => !before.Contains(h) && Win.ProcessName(h) == "chrome"))
        {
            Win.Close(h);
        }
    }
}

internal static class OpenBench
{
    public static async Task RunAsync(string[] targets, TimeSpan watch)
    {
        // A very long limit, so we see how long reads really take instead of when they give up.
        var reader = new UiaTreeReader(new ElementRegistry(), new ReaderOptions { Timeout = TimeSpan.FromSeconds(120) });
        Console.WriteLine($"{"target",-16}{"process",-22}{"appear s",9}{"1st ms",9}{"1st el",8}{"max ms",9}{"p90 ms",9}{"end el",8}{"reads",7}{"errors",8}{">5s",5}");
        foreach (var t in targets)
        {
            var eq = t.IndexOf('=', StringComparison.Ordinal);
            var label = t[..eq];
            var cmd = t[(eq + 1)..].Split('|', 2);
            var before = Win.VisibleTopLevelWindows().ToHashSet();
            var sw = Stopwatch.StartNew();
            using (Process.Start(new ProcessStartInfo(cmd[0], cmd.Length > 1 ? cmd[1] : string.Empty) { UseShellExecute = true }))
            {
            }

            nint hwnd = 0;
            while (hwnd == 0 && sw.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(100);
                hwnd = Win.VisibleTopLevelWindows().FirstOrDefault(h => !before.Contains(h) && Win.ProcessName(h) is not null);
            }

            if (hwnd == 0)
            {
                Console.WriteLine($"{label,-16}no new window within 30 s");
                continue;
            }

            var appear = sw.Elapsed.TotalSeconds;
            var name = Win.ProcessName(hwnd) ?? "?";
            var times = new List<double>();
            var errors = new List<string>();
            int first = -1, last = 0;
            var watchSw = Stopwatch.StartNew();
            while (watchSw.Elapsed < watch)
            {
                var one = Stopwatch.StartNew();
                try
                {
                    var snap = reader.ReadWindow(hwnd);
                    last = snap.Count;
                    if (first < 0)
                    {
                        first = snap.Count;
                    }
                }
                catch (COMException ex)
                {
                    errors.Add($"0x{ex.HResult:X8}");
                }

                times.Add(one.Elapsed.TotalMilliseconds);
                await Task.Delay(300);
            }

            var sorted = times.Order().ToArray();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label,-16}{(name.Length <= 21 ? name : name[..21]),-22}{appear,9:F1}{times[0],9:F0}{first,8}{sorted[^1],9:F0}{sorted[(int)(sorted.Length * 0.9)],9:F0}{last,8}{times.Count,7}{errors.Count,8}{times.Count(x => x > 5000),5}{(errors.Count > 0 ? "  " + string.Join(",", errors.Distinct()) : string.Empty)}"));
            Win.Close(hwnd);
            await Task.Delay(2000);
        }

        Console.WriteLine("\nappear = launch to window; 1st = first read (page still loading); max/p90 over 12 s of reads every 0.3 s; el = elements; >5s = reads that the old 5 s limit would have failed.");
    }
}

internal static partial class Win
{
    public static void Close(nint hwnd) => PostMessageW(hwnd, 0x0010, 0, 0);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}

internal static partial class Win
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const int DWMWA_CLOAKED = 14;

    private delegate bool EnumProc(nint hwnd, nint lParam);

    public static List<nint> VisibleTopLevelWindows()
    {
        var list = new List<nint>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && !IsIconic(h) && GetWindowTextLengthW(h) > 0
                && (GetWindowLongPtrW(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) == 0
                && !(DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, 4) == 0 && cloaked != 0))
            {
                list.Add(h);
            }

            return true;
        }, 0);
        return list;
    }

    public static string? ProcessName(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId)
        {
            return null;
        }

        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial long GetWindowLongPtrW(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);
}
