using System.Globalization;
using System.Text;

namespace UniDocs.Services;

internal static class DarkScreenshot
{
    // Poppler emits uncompressed PPM with a three-line header when no image format is requested.
    public static byte[]? IncreaseContrast(byte[] ppm)
    {
        if (!ppm.AsSpan().StartsWith("P6\n"u8)) return null;
        var body = ppm.AsSpan(3);
        int dimensionsEnd = body.IndexOf((byte)'\n');
        if (dimensionsEnd < 0 || dimensionsEnd > 20) return null;
        var dimensions = Encoding.ASCII.GetString(body[..dimensionsEnd]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (dimensions.Length != 2 || !int.TryParse(dimensions[0], out int width) ||
            !int.TryParse(dimensions[1], out int height) ||
            width is < 1 or > PdfScanPage.MaxPixels || height is < 1 or > PdfScanPage.MaxPixels)
            return null;

        body = body[(dimensionsEnd + 1)..];
        if (!body.StartsWith("255\n"u8)) return null;
        body = body[4..];
        int pixels = width * height;
        if (body.Length != pixels * 3) return null;

        int dark = 0;
        int minimum = 255;
        int maximum = 0;
        for (int i = 1; i < body.Length; i += 3)
        {
            int green = body[i];
            if (green < 95) dark++;
            minimum = Math.Min(minimum, green);
            maximum = Math.Max(maximum, green);
        }
        if (dark < pixels * 0.55 || maximum - minimum < 60) return null;

        // The green channel distinguishes cyan text from blue editor selections. Invert to dark text on light.
        byte[] header = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"P5\n{width} {height}\n255\n"));
        var output = new byte[header.Length + pixels];
        header.CopyTo(output, 0);
        for (int i = 0; i < pixels; i++)
            output[header.Length + i] = (byte)((maximum - body[i * 3 + 1]) * 255 / (maximum - minimum));
        return output;
    }
}
