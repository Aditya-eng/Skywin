using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using Skywin.Perception.Uia;

namespace Skywin.Perception.Capture;

/// <summary>
/// Draws element ids from the UIA tree onto a frame ("set-of-marks"), so a vision model can
/// answer "click #42" instead of guessing pixel coordinates. Also encodes frames for upload.
/// </summary>
public static class SetOfMarks
{
    private static readonly HashSet<string> InteractiveRoles = new(StringComparer.Ordinal)
    {
        "button", "checkbox", "combobox", "edit", "link", "listitem", "menuitem", "radio", "slider",
        "spinner", "tab", "treeitem", "splitbutton", "dataitem", "headeritem",
    };

    /// <summary>True for roles worth a mark (things you can click, type into or select).</summary>
    public static bool IsInteractive(string role) => InteractiveRoles.Contains(role);

    /// <summary>Visible interactive elements of a snapshot that fall inside <paramref name="area"/>.</summary>
    public static IReadOnlyList<UiNode> MarkableNodes(UiNode root, PixelRect area)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.DescendantsAndSelf()
            .Where(n => IsInteractive(n.Role) && (n.State & UiState.Offscreen) == 0 && !n.Bounds.IsEmpty && Intersects(n.Bounds, area))
            .ToList();
    }

    /// <summary>Returns a copy of <paramref name="frame"/> as a bitmap with numbered boxes drawn on it.</summary>
    public static Bitmap Draw(Frame frame, IEnumerable<UiNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(nodes);

        var bmp = ToBitmap(frame);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.None;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var font = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var box = new Pen(Color.FromArgb(230, 255, 0, 110), 1.5f);
        using var tagFill = new SolidBrush(Color.FromArgb(230, 255, 0, 110));

        foreach (var n in nodes)
        {
            var r = new Rectangle(n.Bounds.X - frame.Bounds.X, n.Bounds.Y - frame.Bounds.Y, n.Bounds.Width, n.Bounds.Height);
            g.DrawRectangle(box, r);

            var label = n.Id.ToString(CultureInfo.InvariantCulture);
            var size = g.MeasureString(label, font);
            var tag = new RectangleF(r.X, Math.Max(0, r.Y - size.Height + 2), size.Width, size.Height - 2);
            g.FillRectangle(tagFill, tag);
            g.DrawString(label, font, Brushes.White, tag.X, tag.Y - 1);
        }

        return bmp;
    }

    /// <summary>Copies a frame into a GDI+ bitmap.</summary>
    public static Bitmap ToBitmap(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var bmp = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (var y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(frame.Pixels, y * frame.Stride, data.Scan0 + (y * data.Stride), frame.Width * 4);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        return bmp;
    }

    /// <summary>Encodes as JPEG, optionally scaling the longest side down to <paramref name="maxSide"/>.</summary>
    public static byte[] EncodeJpeg(Bitmap image, int quality = 80, int maxSide = 1568)
    {
        ArgumentNullException.ThrowIfNull(image);
        var scale = Math.Min(1.0, maxSide / (double)Math.Max(image.Width, image.Height));
        using var scaled = scale < 1.0 ? new Bitmap(image, (int)(image.Width * scale), (int)(image.Height * scale)) : null;
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
        using var ms = new MemoryStream();
        (scaled ?? image).Save(ms, codec, parameters);
        return ms.ToArray();
    }

    private static bool Intersects(PixelRect a, PixelRect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
}
