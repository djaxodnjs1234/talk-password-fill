using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace TalkPasswordFill;

/// <summary>The key-tile logo, embedded once and served at the size Windows asks for.</summary>
internal static class Brand
{
    internal static readonly Color Accent = Color.FromArgb(255, 205, 64);
    internal static readonly Color AccentHover = Color.FromArgb(255, 196, 36);
    internal static readonly Color AccentPressed = Color.FromArgb(240, 178, 20);
    internal static readonly Color Ink = Color.FromArgb(41, 31, 28);

    private static Stream Resource(string name) =>
        typeof(Brand).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Missing resource {name}.");

    internal static Icon Icon(Size size)
    {
        using var stream = Resource("TalkPasswordFill.AppIcon.ico");
        return new Icon(stream, size);
    }

    /// <summary>The notification-area icon for the current DPI (16, 20, 24 or 32 px).</summary>
    internal static Icon TrayIcon() => Icon(SystemInformation.SmallIconSize);

    internal static Icon WindowIcon() => Icon(new Size(32, 32));

    /// <summary>The logo resampled once to exactly <paramref name="pixels"/> so it stays sharp at any DPI.</summary>
    internal static Bitmap Logo(int pixels)
    {
        using var stream = Resource("TalkPasswordFill.Logo.png");
        using var source = new Bitmap(stream);
        var logo = new Bitmap(pixels, pixels);
        using var graphics = Graphics.FromImage(logo);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.DrawImage(source, new Rectangle(0, 0, pixels, pixels));
        return logo;
    }
}
