using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Skywin.Perception.Search;

/// <summary>A recognised word and where it is on screen (physical pixels).</summary>
public sealed record OcrWord(string Text, PixelRect Bounds);

/// <summary>A recognised line of words.</summary>
public sealed record OcrLine(IReadOnlyList<OcrWord> Words)
{
    /// <summary>The words joined by spaces.</summary>
    public string Text => string.Join(' ', Words.Select(w => w.Text));
}

/// <summary>
/// Reads text from pixels with the OCR engine built into Windows (no download, nothing leaves
/// the PC). Used when an app does not describe its screen through UI Automation: canvas
/// apps, images, remote desktops, some web content. Skywin's own overlay is hidden from capture.
/// </summary>
public static partial class ScreenOcr
{
    private static readonly Lazy<OcrEngine?> Engine = new(OcrEngine.TryCreateFromUserProfileLanguages);

    /// <summary>True when Windows has an OCR language installed for this user.</summary>
    public static bool Available => Engine.Value is not null;

    /// <summary>The whole desktop across all monitors, in physical pixels.</summary>
    public static PixelRect VirtualScreen() =>
        new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    /// <summary>
    /// Recognises the text in a screen region. Large regions are read in overlapping tiles, because
    /// the engine accepts images only up to <see cref="OcrEngine.MaxImageDimension"/> pixels a side.
    /// </summary>
    public static async Task<IReadOnlyList<OcrLine>> ReadAsync(PixelRect region, CancellationToken ct = default)
    {
        if (Engine.Value is not { } engine || region.IsEmpty)
        {
            return [];
        }

        var frame = ScreenCapture.Capture(region);
        var max = (int)OcrEngine.MaxImageDimension;
        const int overlap = 160;
        var lines = new List<OcrLine>();
        for (var ty = 0; ty < frame.Height; ty += max - overlap)
        {
            for (var tx = 0; tx < frame.Width; tx += max - overlap)
            {
                ct.ThrowIfCancellationRequested();
                var tw = Math.Min(max, frame.Width - tx);
                var th = Math.Min(max, frame.Height - ty);
                if (tw < 40 || th < 20)
                {
                    continue;
                }

                var tile = new byte[tw * th * 4];
                for (var row = 0; row < th; row++)
                {
                    Buffer.BlockCopy(frame.Pixels, ((ty + row) * frame.Stride) + (tx * 4), tile, row * tw * 4, tw * 4);
                }

                for (var i = 3; i < tile.Length; i += 4)
                {
                    tile[i] = 255; // screen captures carry no alpha
                }

                using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(tile.AsBuffer(), BitmapPixelFormat.Bgra8, tw, th, BitmapAlphaMode.Premultiplied);
                var result = await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                foreach (var line in result.Lines)
                {
                    var words = line.Words
                        .Select(w => new OcrWord(w.Text, new PixelRect(region.X + tx + (int)w.BoundingRect.X, region.Y + ty + (int)w.BoundingRect.Y, (int)Math.Ceiling(w.BoundingRect.Width), (int)Math.Ceiling(w.BoundingRect.Height))))
                        .ToList();
                    if (words.Count > 0 && !lines.Any(l => SameLine(l, words)))
                    {
                        lines.Add(new OcrLine(words));
                    }
                }
            }
        }

        return lines;
    }

    // A line read twice where two tiles overlap.
    private static bool SameLine(OcrLine a, List<OcrWord> words) =>
        a.Words.Count == words.Count && a.Words[0].Text == words[0].Text
        && Math.Abs(a.Words[0].Bounds.X - words[0].Bounds.X) < 6 && Math.Abs(a.Words[0].Bounds.Y - words[0].Bounds.Y) < 6;

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
