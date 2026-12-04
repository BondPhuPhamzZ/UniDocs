using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace UniDocs.Services;

public sealed record Passage(string Source, string Text);

public static class DocumentPassages
{
    const int MaxSections = 300;
    const int MaxScannedPages = 24;
    const int MaxChunks = 600;
    const int ChunkSize = 1100;

    public static async Task<List<Passage>> ReadAsync(FileInfo file, CancellationToken token,
        Func<FileInfo, int, CancellationToken, Task<string>>? readScannedPage = null)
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
                    int scannedPages = 0;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(90));
                    for (int i = 1; i <= pdf.NumberOfPages; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var page = pdf.GetPage(i);
                        var text = ContentOrderTextExtractor.GetText(page);
                        if (readScannedPage != null && !text.Any(char.IsLetter) && page.NumberOfImages > 0)
                        {
                            if (++scannedPages > MaxScannedPages)
                                throw new StudyInputException("OCR supports up to 24 scanned pages per file. Try a shorter extract.");
                            try
                            {
                                var recognized = await readScannedPage(file, i, deadline.Token);
                                if (recognized.Any(char.IsLetterOrDigit)) text = recognized;
                            }
                            catch (OperationCanceledException) when (!token.IsCancellationRequested)
                            {
                                throw new StudyInputException("OCR ran out of time. Try a shorter PDF.");
                            }
                        }
                        Add($"Page {i}", text);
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
        if (chunks.Count == 0)
            throw new StudyInputException(file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                ? "No readable text found. Try a clearer scan or a PDF with selectable text."
                : "No readable text found in this Office file. Export image-only pages to PDF to use OCR.");
        return chunks;

        void Add(string source, string text)
        {
            text = Regex.Replace(text, @"\s+", " ").Trim();
            if (!text.Any(char.IsLetterOrDigit)) return;
            int part = 0;
            for (int start = 0; start < text.Length; start += ChunkSize - 120)
            {
                if (chunks.Count >= MaxChunks) throw TooLong();
                int length = Math.Min(ChunkSize, text.Length - start);
                chunks.Add(new Passage($"{source}, passage {++part}", text.Substring(start, length)));
                if (start + length == text.Length) break;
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
                if (xml.LocalName == "p") text.Append(' ');
            }
            else if (inText && xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                text.Append(xml.Value);
        }
        return text.ToString();
    }

    static StudyInputException TooLong() => new("This file exceeds the AI reading limit. Try a shorter extract.");

    public static IReadOnlyList<Passage> Retrieve(IReadOnlyList<Passage> chunks, string question)
    {
        const int limit = 5;
        if (question.Length == 0)
        {
            if (chunks.Count <= limit) return chunks;
            return Enumerable.Range(0, limit).Select(i => chunks[i * (chunks.Count - 1) / (limit - 1)]).ToList();
        }

        var terms = Words(question);
        var matches = chunks.Select(c => (Chunk: c, Hits: Words(c.Text).Intersect(terms).ToArray())).ToList();
        var weights = matches.SelectMany(row => row.Hits).GroupBy(t => t)
            .ToDictionary(g => g.Key, g => Math.Log(1 + (double)chunks.Count / g.Count()));
        return matches.Where(row => row.Hits.Length > 0)
            .OrderByDescending(row => row.Hits.Sum(t => weights[t]))
            .Take(limit).Select(row => row.Chunk).ToList();
    }

    static HashSet<string> Words(string value) =>
        Regex.Matches(value.Normalize().ToLowerInvariant(), @"[\p{L}\p{M}\p{Nd}]+")
            .Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
}

public sealed class StudyInputException(string message) : Exception(message);
