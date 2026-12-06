using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace UniDocs.Services;

public sealed class DocumentSourceImages(IDataProtectionProvider protection, DocumentUploadFile files,
    PdfImageTools tools, ILogger<DocumentSourceImages> logger) : IDisposable
{
    private readonly ITimeLimitedDataProtector protector =
        protection.CreateProtector("UniDocs.StudySourceImage.v1").ToTimeLimitedDataProtector();
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 8 * 1024 * 1024 });
    private readonly SemaphoreSlim renders = new(2);

    internal static string Version(FileInfo file) =>
        string.Create(CultureInfo.InvariantCulture, $"{file.Name}:{file.Length}:{file.LastWriteTimeUtc.Ticks}");

    internal string? CreateTicket(int id, string? version, Passage passage)
    {
        if (version is null || passage.Page is not int page || passage.Crop is not PdfCrop crop)
            return null;
        return protector.Protect(JsonSerializer.Serialize(new SourceReference(id, version, page, crop)),
            TimeSpan.FromMinutes(30));
    }

    public async Task<byte[]?> Get(int id, string storedPath, string? ticket, CancellationToken token)
    {
        if (string.IsNullOrEmpty(ticket) || ticket.Length > 1024) return null;
        SourceReference? reference;
        try { reference = JsonSerializer.Deserialize<SourceReference>(protector.Unprotect(ticket)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return null; }
        if (reference is null || reference.DocumentId != id || reference.Page is < 1 or > 300) return null;

        var file = files.Find(storedPath);
        if (file is null || !file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
            reference.Version != Version(file)) return null;
        if (cache.TryGetValue(reference, out byte[]? image)) return image;
        if (!renders.Wait(0)) return null;
        try
        {
            if (cache.TryGetValue(reference, out image)) return image;
            image = await tools.SourceImage(file, reference.Page, reference.Crop, token);
            if (image.Length < 3 || image[0] != 0xff || image[1] != 0xd8 || image[2] != 0xff)
                return null;
            cache.Set(reference, image, new MemoryCacheEntryOptions()
                .SetSize(image.Length).SetAbsoluteExpiration(TimeSpan.FromMinutes(10)));
            return image;
        }
        catch (PdfToolException ex)
        {
            logger.LogWarning("Study source image unavailable for document {DocumentId}, page {Page}: {Reason}",
                id, reference.Page, ex.Message);
            return null;
        }
        finally { renders.Release(); }
    }

    public void Dispose() { cache.Dispose(); renders.Dispose(); }

    private sealed record SourceReference(int DocumentId, string Version, int Page, PdfCrop Crop);
}
