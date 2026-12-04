using System.Numerics;
using UglyToad.PdfPig.Content;

namespace UniDocs.Services;

internal readonly record struct PdfCrop(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

internal readonly record struct PdfScanPage(int Number, int Width, int Height, bool HasSlideGrid)
{
    public const int MaxPixels = 2400;
    internal IReadOnlyList<PdfCrop> EmbeddedImages { get; init; } = [];

    public static PdfScanPage From(Page page)
    {
        double scale = MaxPixels / Math.Max(page.Width, page.Height);
        int width = (int)Math.Ceiling(page.Width * scale);
        int height = (int)Math.Ceiling(page.Height * scale);
        int headings = 0;
        var embedded = new List<PdfCrop>();
        if (page.Rotation.Value == 0 && width >= 2 && height >= 2)
        {
            var origin = page.CropBox.Bounds;
            foreach (var image in page.GetImages())
            {
                var bounds = image.BoundingBox;
                int x = Math.Clamp((int)Math.Round((bounds.Left - origin.Left) * scale), 0, width);
                int y = Math.Clamp((int)Math.Round((origin.Top - bounds.Top) * scale), 0, height);
                int right = Math.Clamp((int)Math.Round((bounds.Right - origin.Left) * scale), x, width);
                int bottom = Math.Clamp((int)Math.Round((origin.Top - bounds.Bottom) * scale), y, height);
                if (right - x >= width / 6 && bottom - y >= height / 12)
                    embedded.Add(new PdfCrop(x, y, right - x, bottom - y));

                double center = ((bounds.Left + bounds.Right) / 2 - origin.Left) / page.Width;
                double top = (origin.Top - bounds.Top) / page.Height;
                if (bounds.Width / page.Width is < 0.44 or > 0.53 ||
                    bounds.Height / page.Height is < 0.026 or > 0.11 ||
                    Math.Min(Math.Abs(center - 0.25), Math.Abs(center - 0.75)) > 0.035)
                    continue;

                int column = center < 0.5 ? 0 : 1;
                if (top is >= -0.025 and <= 0.075) headings |= 1 << column;
                if (top is >= 0.475 and <= 0.575) headings |= 1 << (column + 2);
            }
        }

        // Require evidence in at least three distinct slide positions. A scan or two-column handout stays intact.
        return new PdfScanPage(page.Number, width, height, BitOperations.PopCount((uint)headings) >= 3)
        {
            EmbeddedImages = embedded
        };
    }

    public PdfCrop GetSlide(int position)
    {
        int middleX = Width / 2;
        int middleY = Height / 2;
        bool right = position is 2 or 4;
        bool lower = position >= 3;
        return new PdfCrop(right ? middleX : 0, lower ? middleY : 0,
            right ? Width - middleX : middleX, lower ? Height - middleY : middleY);
    }
}
