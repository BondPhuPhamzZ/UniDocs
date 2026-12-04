using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UniDocs.Services;

internal sealed record PdfOcrBlock(string Text, int? SlidePosition = null, PdfCrop? Crop = null,
    bool NeedsVerification = false);

internal static class PdfOcrBlocks
{
    public static IReadOnlyList<PdfOcrBlock> Parse(string tsv, PdfScanPage page, PdfCrop? crop, int? slidePosition)
    {
        var words = ReadWords(tsv);
        var blocks = new List<PdfOcrBlock>();
        int offsetX = crop?.X ?? 0;
        int offsetY = crop?.Y ?? 0;
        int maxRight = crop?.Right ?? page.Width;
        int maxBottom = crop?.Bottom ?? page.Height;

        foreach (var paragraph in GroupParagraphs(words, slidePosition.HasValue))
        {
            var builder = new StringBuilder();
            int left = paragraph.Min(word => word.Box.X);
            double characterWidth = Math.Max(1, paragraph.Average(word => (double)word.Box.Width / word.Text.Length));
            foreach (var line in paragraph.GroupBy(word => (word.Block, word.Paragraph, word.Line)))
            {
                if (builder.Length > 0) builder.Append('\n');
                int previousRight = left;
                bool first = true;
                foreach (var word in line)
                {
                    int spaces = (int)Math.Round((word.Box.X - previousRight) / characterWidth);
                    builder.Append(' ', Math.Clamp(spaces, first ? 0 : 1, 16));
                    builder.Append(word.Text);
                    previousRight = word.Box.Right;
                    first = false;
                }
            }

            string text = builder.ToString();
            if (!text.Any(char.IsLetterOrDigit)) continue;
            var content = paragraph.Where(word => word.Text.Any(char.IsLetterOrDigit)).ToArray();
            bool needsVerification = content.Average(word => word.Confidence) < 65 ||
                content.Count(word => word.Confidence < 55) * 3 >= content.Length ||
                (LooksLikeCode(text) && text.Split('\n').Select(line => line.Trim())
                    .Any(line => line.Length == 1 && char.IsLetter(line[0])));

            int x = Math.Clamp(left + offsetX - 18, offsetX, maxRight);
            int y = Math.Clamp(paragraph.Min(word => word.Box.Y) + offsetY - 18, offsetY, maxBottom);
            int right = Math.Clamp(paragraph.Max(word => word.Box.Right) + offsetX + 18, x, maxRight);
            int bottom = Math.Clamp(paragraph.Max(word => word.Box.Bottom) + offsetY + 18, y, maxBottom);
            var excerpt = new PdfCrop(x, y, right - x, bottom - y);
            bool previewable = excerpt.Width > 0 && excerpt.Height > 0 &&
                excerpt.Width * excerpt.Height <= 0.34 * page.Width * page.Height;
            blocks.Add(new PdfOcrBlock(text, slidePosition, previewable ? excerpt : null, needsVerification));
        }

        return blocks;
    }

    internal static bool LooksLikeCode(string text) =>
        Regex.IsMatch(text, """\b(?:asp-[a-z]+|[A-Za-z_][A-Za-z_0-9]*\s*=\s*["']|[A-Za-z_][A-Za-z_0-9]*\([^\r\n]*\);)|@model\s""",
            RegexOptions.CultureInvariant);

    private static List<List<OcrWord>> GroupParagraphs(List<OcrWord> words, bool slide)
    {
        var paragraphs = new List<List<OcrWord>>();
        PdfCrop previous = default;
        foreach (var paragraph in words.GroupBy(word => (word.Block, word.Paragraph)))
        {
            int x = paragraph.Min(word => word.Box.X);
            int y = paragraph.Min(word => word.Box.Y);
            int right = paragraph.Max(word => word.Box.Right);
            int bottom = paragraph.Max(word => word.Box.Bottom);
            int gap = y - previous.Bottom;
            int overlap = Math.Min(right, previous.Right) - Math.Max(x, previous.X);
            // OCR may split a short code block at its braces. Keep nearby aligned lines together within a slide.
            if (slide && paragraphs.Count > 0 && gap is >= -4 and <= 48 &&
                (overlap >= Math.Min(right - x, previous.Width) * 0.35 || Math.Abs(x - previous.X) <= 32))
            {
                paragraphs[^1].AddRange(paragraph);
                int left = Math.Min(x, previous.X);
                previous = new PdfCrop(left, previous.Y, Math.Max(right, previous.Right) - left,
                    Math.Max(bottom, previous.Bottom) - previous.Y);
            }
            else
            {
                paragraphs.Add(paragraph.ToList());
                previous = new PdfCrop(x, y, right - x, bottom - y);
            }
        }
        return paragraphs;
    }

    private static List<OcrWord> ReadWords(string tsv)
    {
        var words = new List<OcrWord>();
        using var reader = new StringReader(tsv);
        while (reader.ReadLine() is { } line)
        {
            var columns = line.Split('\t', 12);
            if (columns.Length != 12 || columns[0] != "5" || string.IsNullOrWhiteSpace(columns[11])) continue;
            if (!int.TryParse(columns[2], out int block) || !int.TryParse(columns[3], out int paragraph) ||
                !int.TryParse(columns[4], out int textLine) || !Pixel(columns[6], out int x) ||
                !Pixel(columns[7], out int y) || !Pixel(columns[8], out int width) ||
                !Pixel(columns[9], out int height) ||
                !double.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out double confidence) ||
                confidence is < 0 or > 100 || !double.IsFinite(confidence) || width == 0 || height == 0)
                continue;

            words.Add(new OcrWord(block, paragraph, textLine, new PdfCrop(x, y, width, height),
                confidence, columns[11].Trim()));
        }
        return words;
    }

    private static bool Pixel(string value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) &&
        result <= PdfScanPage.MaxPixels + 2;

    private sealed record OcrWord(int Block, int Paragraph, int Line, PdfCrop Box, double Confidence, string Text);
}
