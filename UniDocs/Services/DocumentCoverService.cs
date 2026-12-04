using Microsoft.Extensions.Caching.Memory;

namespace UniDocs.Services;

public sealed class DocumentCoverService(IWebHostEnvironment environment, PdfImageTools imageTools,
    ILogger<DocumentCoverService> logger) : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 20 * 1024 * 1024 });
    private readonly SemaphoreSlim workers = new(3);
    private readonly SemaphoreSlim requests = new(20);
    private readonly SemaphoreSlim[] fileLocks = Enumerable.Range(0, 16).Select(_ => new SemaphoreSlim(1)).ToArray();

    public async Task<byte[]?> Get(int id, string storedPath, CancellationToken token)
    {
        var file = DocumentUploadFile.Find(environment.WebRootPath, storedPath);
        if (file is null || !file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            || file.Length > 50 * 1024 * 1024) return null;

        var key = (id, file.Name, file.Length, file.LastWriteTimeUtc.Ticks);
        if (cache.TryGetValue(key, out byte[]? cover)) return cover;
        if (!requests.Wait(0)) return null;
        try
        {
            var gate = fileLocks[(int)((uint)id % fileLocks.Length)];
            await gate.WaitAsync(token);
            try
            {
                if (cache.TryGetValue(key, out cover)) return cover;
                await workers.WaitAsync(token);
                try
                {
                    cover = await imageTools.Cover(file, token);
                    if (cover.Length < 3 || cover[0] != 0xFF || cover[1] != 0xD8 || cover[2] != 0xFF)
                        throw new PdfToolException("The renderer did not return a JPEG.");
                    cache.Set(key, cover, new MemoryCacheEntryOptions()
                        .SetSize(cover.Length).SetAbsoluteExpiration(TimeSpan.FromHours(1)));
                    return cover;
                }
                catch (PdfToolException ex)
                {
                    logger.LogWarning("Could not render cover for document {DocumentId}: {Reason}", id, ex.Message);
                    cache.Set<byte[]?>(key, null, new MemoryCacheEntryOptions()
                        .SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(1)));
                    return null;
                }
                finally { workers.Release(); }
            }
            finally { gate.Release(); }
        }
        finally { requests.Release(); }
    }

    public void Dispose()
    {
        cache.Dispose();
        requests.Dispose();
        workers.Dispose();
        foreach (var gate in fileLocks) gate.Dispose();
    }
}
