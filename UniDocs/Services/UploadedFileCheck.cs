using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace UniDocs.Services;

/// <summary>Confirms that a file really is the format its extension claims before it is shared.</summary>
public static class UploadedFileCheck
{
    public static readonly IReadOnlyCollection<string> Extensions =
        [".pdf", ".doc", ".docx", ".ppt", ".pptx", ".xls", ".xlsx"];

    private const long MaxExpandedOfficeSize = 500L * 1024 * 1024;
    private const string Macros = "Files with macros are not accepted. Save a copy without macros and upload that.";
    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>Returns a message for the uploader, or null when the file is acceptable.</summary>
    public static string? FindProblem(FileInfo file, string extension)
    {
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        return extension switch
        {
            ".pdf" => CheckPdf(stream),
            ".docx" => CheckOfficeXml(stream, "word/", "Word"),
            ".pptx" => CheckOfficeXml(stream, "ppt/", "PowerPoint"),
            ".xlsx" => CheckOfficeXml(stream, "xl/", "Excel"),
            ".doc" => CheckLegacyOffice(stream, "Word", "WordDocument"),
            ".ppt" => CheckLegacyOffice(stream, "PowerPoint", "PowerPoint Document"),
            ".xls" => CheckLegacyOffice(stream, "Excel", "Workbook", "Book"),
            _ => "Only PDF, Word, PowerPoint and Excel files are allowed."
        };
    }

    private static string? CheckPdf(Stream stream)
    {
        const string invalid = "This file is not a readable PDF. Export it again and retry.";
        var head = new byte[1024];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (head.AsSpan(0, read).IndexOf("%PDF-"u8) < 0) return invalid;
        stream.Position = 0;
        try
        {
            using var pdf = PdfDocument.Open(stream);
            return pdf.NumberOfPages > 0 ? null : invalid;
        }
        catch (PdfDocumentEncryptedException)
        {
            return "This PDF is password protected. Upload a copy that opens without a password.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return invalid; // The parser reports damaged files through many exception types.
        }
    }

    private static string? CheckOfficeXml(Stream stream, string folder, string product)
    {
        var invalid = $"This file is not a valid {product} document. Save it again and retry.";
        if (StartsWithOleSignature(stream))
            return $"This file is password protected or uses an older {product} format. Save an unprotected copy and retry.";
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > 10_000 || archive.Entries.Sum(entry => entry.Length) > MaxExpandedOfficeSize)
                return "This file expands to too much data. Try a smaller document.";
            if (archive.Entries.Any(entry => entry.Name.Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
                return Macros;
            return archive.GetEntry("[Content_Types].xml") is not null && archive.Entries.Any(entry =>
                entry.FullName.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
                entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) ? null : invalid;
        }
        catch (InvalidDataException) { return invalid; }
    }

    private static string? CheckLegacyOffice(Stream stream, string product, params string[] mainStreams)
    {
        if (!StartsWithOleSignature(stream)) return $"This file is not a valid {product} document. Save it again and retry.";
        // Entry names in the OLE directory are UTF-16 and null terminated.
        var names = mainStreams.Append("_VBA_PROJECT").Select(name => Encoding.Unicode.GetBytes(name + '\0')).ToArray();
        var found = FindAll(stream, names);
        if (found[^1]) return Macros;
        return found.Take(mainStreams.Length).Any(match => match) ? null
            : $"This file is not a valid {product} document. Save it again and retry.";
    }

    private static bool StartsWithOleSignature(Stream stream)
    {
        var head = new byte[OleSignature.Length];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        return head.AsSpan(0, read).SequenceEqual(OleSignature);
    }

    private static bool[] FindAll(Stream stream, byte[][] patterns)
    {
        var found = new bool[patterns.Length];
        int overlap = patterns.Max(pattern => pattern.Length) - 1;
        var buffer = new byte[128 * 1024];
        int kept = 0;
        int read;
        while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            int length = kept + read;
            for (int i = 0; i < patterns.Length; i++)
                found[i] |= buffer.AsSpan(0, length).IndexOf(patterns[i]) >= 0;
            kept = Math.Min(overlap, length);
            buffer.AsSpan(length - kept, kept).CopyTo(buffer);
        }
        return found;
    }
}
