// Perception benchmark. Reads every visible top-level window and prints timings and sizes.
// Prints only process names and numbers, never window titles or contents.
//
//   dotnet run -c Release --project bench/Skywin.Bench            all visible windows
//   dotnet run -c Release --project bench/Skywin.Bench -- notepad  only matching process names
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;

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
