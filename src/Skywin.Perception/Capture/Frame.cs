namespace Skywin.Perception.Capture;

using Skywin.Perception.Uia;

/// <summary>
/// A captured image: 32-bit BGRA pixels, top-down rows.
/// </summary>
/// <param name="Bounds">Where on screen the frame came from (physical pixels).</param>
/// <param name="Stride">Bytes per row.</param>
/// <param name="Pixels">Pixel data, <c>Stride * Bounds.Height</c> bytes.</param>
public sealed record Frame(PixelRect Bounds, int Stride, byte[] Pixels)
{
    /// <summary>Width in pixels.</summary>
    public int Width => Bounds.Width;

    /// <summary>Height in pixels.</summary>
    public int Height => Bounds.Height;

    /// <summary>True when Skywin's own on-screen windows were left in (live video frames while recordings show the overlay).</summary>
    public bool IncludesOwnWindows { get; init; }
}
