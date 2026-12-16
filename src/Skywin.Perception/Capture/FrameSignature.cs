using Skywin.Perception.Uia;

namespace Skywin.Perception.Capture;

/// <summary>Result of comparing two frame signatures.</summary>
/// <param name="ChangedCells">How many grid cells changed noticeably.</param>
/// <param name="ChangedFraction">ChangedCells as a fraction of all cells.</param>
/// <param name="Region">Bounding box of changed cells in frame pixels; empty when nothing changed.</param>
public readonly record struct FrameChange(int ChangedCells, double ChangedFraction, PixelRect Region)
{
    /// <summary>True when anything changed.</summary>
    public bool Any => ChangedCells > 0;
}

/// <summary>
/// A tiny fingerprint of a frame: mean brightness per cell of a coarse grid.
/// Comparing two fingerprints tells whether the screen changed and where, cheaply
/// enough to run on every frame, so unchanged frames are never sent to the model.
/// </summary>
public sealed class FrameSignature
{
    private readonly byte[] _cells;

    private FrameSignature(int grid, int width, int height, byte[] cells)
    {
        Grid = grid;
        Width = width;
        Height = height;
        _cells = cells;
    }

    /// <summary>Cells per side.</summary>
    public int Grid { get; }

    /// <summary>Source frame width.</summary>
    public int Width { get; }

    /// <summary>Source frame height.</summary>
    public int Height { get; }

    /// <summary>Computes the signature of a frame.</summary>
    public static FrameSignature Compute(Frame frame, int grid = 32)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return Compute(frame.Pixels, frame.Width, frame.Height, frame.Stride, grid);
    }

    /// <summary>Computes the signature of raw BGRA pixels.</summary>
    public static FrameSignature Compute(ReadOnlySpan<byte> bgra, int width, int height, int stride, int grid = 32)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(grid, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);

        var sums = new long[grid * grid];
        var counts = new int[grid * grid];

        // Sample every other pixel in each direction: plenty for change detection, 4x faster.
        for (var y = 0; y < height; y += 2)
        {
            var cy = y * grid / height;
            var row = bgra.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x += 2)
            {
                var cx = x * grid / width;
                var i = x * 4;
                var luma = ((row[i + 2] * 77) + (row[i + 1] * 150) + (row[i] * 29)) >> 8; // R G B weights
                var c = (cy * grid) + cx;
                sums[c] += luma;
                counts[c]++;
            }
        }

        var cells = new byte[grid * grid];
        for (var c = 0; c < cells.Length; c++)
        {
            cells[c] = counts[c] == 0 ? (byte)0 : (byte)(sums[c] / counts[c]);
        }

        return new FrameSignature(grid, width, height, cells);
    }

    /// <summary>
    /// Compares with a newer signature of the same-sized frame. A cell counts as changed
    /// when its mean brightness moved by more than <paramref name="threshold"/> levels.
    /// </summary>
    public FrameChange CompareTo(FrameSignature newer, int threshold = 3)
    {
        ArgumentNullException.ThrowIfNull(newer);
        if (newer.Grid != Grid || newer.Width != Width || newer.Height != Height)
        {
            // Different size: treat the whole frame as changed.
            return new FrameChange(newer.Grid * newer.Grid, 1, new PixelRect(0, 0, newer.Width, newer.Height));
        }

        int changed = 0, minX = Grid, minY = Grid, maxX = -1, maxY = -1;
        for (var cy = 0; cy < Grid; cy++)
        {
            for (var cx = 0; cx < Grid; cx++)
            {
                var c = (cy * Grid) + cx;
                if (Math.Abs(_cells[c] - newer._cells[c]) > threshold)
                {
                    changed++;
                    minX = Math.Min(minX, cx);
                    minY = Math.Min(minY, cy);
                    maxX = Math.Max(maxX, cx);
                    maxY = Math.Max(maxY, cy);
                }
            }
        }

        if (changed == 0)
        {
            return default;
        }

        // Convert cell bounds back to pixels (inclusive cell range).
        var x0 = minX * Width / Grid;
        var y0 = minY * Height / Grid;
        var x1 = ((maxX + 1) * Width / Grid) - 1;
        var y1 = ((maxY + 1) * Height / Grid) - 1;
        return new FrameChange(changed, changed / (double)(Grid * Grid), new PixelRect(x0, y0, x1 - x0 + 1, y1 - y0 + 1));
    }
}
