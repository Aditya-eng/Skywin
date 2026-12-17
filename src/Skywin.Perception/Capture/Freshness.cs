using Skywin.Perception.Uia;

namespace Skywin.Perception.Capture;

/// <summary>
/// Detects whether the pixels under a point changed since a reference frame, so an action
/// aimed at coordinates the model saw earlier does not land on something else.
/// </summary>
public static class Freshness
{
    /// <summary>Half the side of the square compared around the point.</summary>
    public const int Radius = 32;

    /// <summary>Cell side in pixels; the region is compared cell by cell.</summary>
    public const int Cell = 8;

    /// <summary>Mean per-channel difference above which a cell counts as changed (hover tints stay below).</summary>
    public const int CellThreshold = 28;

    /// <summary>Changed-cell fraction above which the region counts as different.</summary>
    public const double ChangedFraction = 0.35;

    /// <summary>The square around a point that is compared, clipped to <paramref name="within"/>.</summary>
    public static PixelRect RegionAround(int x, int y, PixelRect within)
    {
        var left = Math.Max(x - Radius, within.X);
        var top = Math.Max(y - Radius, within.Y);
        var right = Math.Min(x + Radius, within.X + within.Width);
        var bottom = Math.Min(y + Radius, within.Y + within.Height);
        return right <= left || bottom <= top ? default : new PixelRect(left, top, right - left, bottom - top);
    }

    /// <summary>True when the point lies inside the frame.</summary>
    public static bool Covers(Frame frame, int x, int y) =>
        x >= frame.Bounds.X && y >= frame.Bounds.Y && x < frame.Bounds.X + frame.Width && y < frame.Bounds.Y + frame.Height;

    /// <summary>
    /// Fraction (0..1) of cells in <paramref name="region"/> (screen coordinates) that differ between
    /// two frames. Both frames must contain the region.
    /// </summary>
    public static double ChangedCells(Frame reference, Frame now, PixelRect region)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(now);
        if (region.IsEmpty)
        {
            return 0;
        }

        int cells = 0, changed = 0;
        for (var cy = region.Y; cy < region.Y + region.Height; cy += Cell)
        {
            for (var cx = region.X; cx < region.X + region.Width; cx += Cell)
            {
                var w = Math.Min(Cell, region.X + region.Width - cx);
                var h = Math.Min(Cell, region.Y + region.Height - cy);
                long diff = 0;
                for (var y = cy; y < cy + h; y++)
                {
                    var ra = ((y - reference.Bounds.Y) * reference.Stride) + ((cx - reference.Bounds.X) * 4);
                    var rb = ((y - now.Bounds.Y) * now.Stride) + ((cx - now.Bounds.X) * 4);
                    for (var i = 0; i < w * 4; i++)
                    {
                        if ((i & 3) != 3)
                        {
                            diff += Math.Abs(reference.Pixels[ra + i] - now.Pixels[rb + i]);
                        }
                    }
                }

                cells++;
                if (diff / (double)(w * h * 3) > CellThreshold)
                {
                    changed++;
                }
            }
        }

        return cells == 0 ? 0 : changed / (double)cells;
    }
}
