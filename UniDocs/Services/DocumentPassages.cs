using System.IO.Compression;
using System.Text.Json.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace UniDocs.Services;

public sealed record Passage(string Source, string Text)
{
    [JsonIgnore] public int? Page { get; init; }
    [JsonIgnore] internal int? SlidePosition { get; init; }
    [JsonIgnore] internal PdfCrop? Crop { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool NeedsVerification { get; init; }
}

public static class DocumentPassages
{
    const int MaxSections = 300;
    const int MaxScannedPages = 24;
    const int MaxChunks = 600;
    const int ChunkSize = 1100;

    public static Task<List<Passage>> ReadAsync(FileInfo file, CancellationToken token,
        Func<FileInfo, int, CancellationToken, Task<string>>? readScannedPage = null) =>
        ReadStructuredAsync(file, token, readScannedPage is null ? null : async (file, page, token) =>
            [new PdfOcrBlock(await readScannedPage(file, page.Number, token))]);

    internal static async Task<List<Passage>> ReadStructuredAsync(FileInfo file, CancellationToken token,
        Func<FileInfo, PdfScanPage, CancellationToken, Task<IReadOnlyList<PdfOcrBlock>>>? readScannedPage,
        int? requestedPage = null)
    {
        if (file.Length > 12 * 1024 * 1024)
            throw new StudyInputException("AI supports files up to 12 MiB.");

        var chunks = new List<Passage>();
        using var stream = file.OpenRead();
        switch (file.Extension.ToLowerInvariant())
        {
            case ".pdf":
                using (var pdf = PdfDocument.Open(stream))
                {
                    if (pdf.NumberOfPages > MaxSections) throw TooLong();
                    if (requestedPage is int requested && (requested < 1 || requested > pdf.NumberOfPages))
                        return chunks;
                    int scannedPages = 0;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(90));
                    for (int i = requestedPage ?? 1; i <= (requestedPage ?? pdf.NumberOfPages); i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var page = pdf.GetPage(i);
                        var text = ContentOrderTextExtractor.GetText(page);
                        bool hasText = text.Any(char.IsLetterOrDigit);
                        if (readScannedPage != null && page.NumberOfImages > 0 && (!hasText ||
                            Regex.Matches(text, @"[\p{L}\p{Nd}]+").Count < 12 &&
                            page.GetImages().Any(image => image.BoundingBox.Width * image.BoundingBox.Height >=
                                0.55 * page.Width * page.Height)))
                        {
                            if (++scannedPages > MaxScannedPages)
                                throw new StudyInputException("OCR supports up to 24 scanned pages per file. Try a shorter extract.");
                            try
                            {
                                var blocks = await readScannedPage(file, PdfScanPage.From(page), deadline.Token);
                                var native = Regex.Replace(text, @"\s+", " ").Trim();
                                if (blocks.Count == 1 && blocks[0].Crop is null && blocks[0].SlidePosition is null)
                                {
                                    var block = blocks[0];
                                    if (block.Text.Any(char.IsLetterOrDigit))
                                    {
                                        var recognized = Regex.Replace(block.Text, @"\s+", " ");
                                        text = !hasText || recognized.Contains(native, StringComparison.OrdinalIgnoreCase)
                                            ? block.Text : text.TrimEnd() + "\n" + block.Text;
                                        Add($"Page {i}", text, i, block);
                                    }
                                    else Add($"Page {i}", text, i);
                                    continue;
                                }

                                if (hasText && !blocks.Any(block => Regex.Replace(block.Text, @"\s+", " ")
                                    .Contains(native, StringComparison.OrdinalIgnoreCase)))
                                    Add($"Page {i}", text, i);

                                int blockNumber = 0;
                                foreach (var block in blocks)
                                {
                                    string location = block.SlidePosition switch
                                    {
                                        1 => "upper left",
                                        2 => "upper right",
                                        3 => "lower left",
                                        4 => "lower right",
                                        _ => "scan"
                                    };
                                    Add($"Page {i}, {location}, block {++blockNumber}", block.Text, i, block);
                                }
                                continue;
                            }
                            catch (OperationCanceledException) when (!token.IsCancellationRequested)
                            {
                                throw new StudyInputException("OCR ran out of time. Try a shorter PDF.");
                            }
                        }
                        Add($"Page {i}", text, i);
                    }
                }
                break;
            case ".docx":
            case ".pptx":
                using (var archive = new ZipArchive(stream))
                {
                    if (archive.Entries.Count > 4000) throw TooLong();
                    if (file.Extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
                    {
                        var body = archive.GetEntry("word/document.xml") ?? throw new InvalidDataException();
                        Add("Document", ReadXml(body, token));
                    }
                    else
                    {
                        var slides = archive.Entries.Select(e => (Entry: e,
                            Match: Regex.Match(e.FullName, @"^ppt/slides/slide([0-9]{1,6})\.xml$")))
                            .Where(s => s.Match.Success)
                            .OrderBy(s => int.Parse(s.Match.Groups[1].Value)).ToList();
                        if (slides.Count > MaxSections || slides.Sum(s => s.Entry.Length) > 8_000_000)
                            throw TooLong();
                        foreach (var slide in slides)
                            Add($"Slide part {slide.Match.Groups[1].Value}", ReadXml(slide.Entry, token));
                    }
                }
                break;
            default:
                throw new StudyInputException("AI supports PDF, DOCX and PPTX. Convert this file to one of those formats first.");
        }
        if (chunks.Count == 0 && requestedPage is null)
            throw new StudyInputException(file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                ? "No readable text found. Try a clearer scan or a PDF with selectable text."
                : "No readable text found in this Office file. Export image-only pages to PDF to use OCR.");
        return chunks;

        void Add(string source, string text, int? page = null, PdfOcrBlock? ocr = null)
        {
            text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (ocr is null) text = Regex.Replace(text, @"[^\S\n]+", " ");
            if (!text.Any(char.IsLetterOrDigit)) return;
            int part = 0;
            int start = 0;
            while (start < text.Length)
            {
                if (chunks.Count >= MaxChunks) throw TooLong();
                int end = Math.Min(start + ChunkSize, text.Length);
                int boundary = end;
                bool paragraphBreak = false;
                if (end < text.Length)
                {
                    var window = text.AsSpan(start + ChunkSize / 2, ChunkSize / 2);
                    int cut = window.LastIndexOf('\n');
                    paragraphBreak = cut >= 0;
                    if (cut < 0)
                    {
                        cut = window.LastIndexOf(". ".AsSpan(), StringComparison.Ordinal);
                        cut = cut >= 0 ? cut + 1 : window.LastIndexOf(' ');
                    }
                    if (cut >= 0) boundary = start + ChunkSize / 2 + cut;
                }

                var passage = text[start..boundary].Trim();
                if (passage.Any(char.IsLetterOrDigit))
                    chunks.Add(new Passage($"{source}, passage {++part}", passage)
                    {
                        Page = page,
                        SlidePosition = ocr?.SlidePosition,
                        Crop = ocr?.Crop,
                        NeedsVerification = ocr?.NeedsVerification == true
                    });
                if (boundary == text.Length) break;
                start = paragraphBreak ? boundary : Math.Max(start + 1, boundary - 120);
                while (start < boundary && !char.IsWhiteSpace(text[start - 1]) && !char.IsWhiteSpace(text[start])) start++;
                while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
            }
        }
    }

    static string ReadXml(ZipArchiveEntry entry, CancellationToken token)
    {
        if (entry.Length > 8_000_000) throw TooLong();
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8_000_000
        });
        var text = new StringBuilder();
        bool inText = false;
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (xml.NodeType == XmlNodeType.Element)
                inText = xml.LocalName == "t" && !xml.IsEmptyElement;
            else if (xml.NodeType == XmlNodeType.EndElement)
            {
                inText = false;
                if (xml.LocalName == "p") text.Append('\n');
            }
            else if (inText && xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                text.Append(xml.Value);
        }
        return text.ToString();
    }

    static StudyInputException TooLong() => new("This file exceeds the AI reading limit. Try a shorter extract.");

    public static IReadOnlyList<Passage> Retrieve(IReadOnlyList<Passage> chunks, string question) =>
        DocumentRetrieval.Select(chunks, question);
}

public sealed class StudyInputException(string message) : Exception(message);
