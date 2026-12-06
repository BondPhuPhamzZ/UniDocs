using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace UniDocs.Services;

public sealed class PdfImageTools(IConfiguration configuration, ILogger<PdfImageTools>? logger = null)
{
    private readonly SemaphoreSlim ocrSlots = new(2);

    public async Task<string> ReadPage(FileInfo file, int page, CancellationToken token)
    {
        if (!ocrSlots.Wait(0)) throw new PdfToolException("The OCR reader is busy. Try again shortly.");
        try
        {
            var image = await RenderPage(file, page, 2400, "png", token);
            return await Recognize(image, structured: false, token);
        }
        finally { ocrSlots.Release(); }
    }

    internal async Task<IReadOnlyList<PdfOcrBlock>> ReadBlocks(FileInfo file, PdfScanPage page, CancellationToken token)
    {
        if (!ocrSlots.Wait(0)) throw new PdfToolException("The OCR reader is busy. Try again shortly.");
        try
        {
            var blocks = new List<PdfOcrBlock>();
            int retries = 0;
            int count = page.HasSlideGrid ? 4 : 1;
            for (int i = 1; i <= count; i++)
            {
                PdfCrop? crop = page.HasSlideGrid ? page.GetSlide(i) : null;
                var png = await RenderPage(file, page.Number, PdfScanPage.MaxPixels, "png", token, crop, cropBox: true);
                var data = await Recognize(png, structured: true, token);
                var slideBlocks = PdfOcrBlocks.Parse(data, page, crop, page.HasSlideGrid ? i : null);
                blocks.AddRange(slideBlocks);

                if (crop is not PdfCrop slide || retries >= 2) continue;
                var screenshot = page.EmbeddedImages.Where(image =>
                    image.X >= slide.X && image.Y >= slide.Y && image.Right <= slide.Right && image.Bottom <= slide.Bottom &&
                    image.Width * image.Height >= slide.Width * slide.Height * 0.24 &&
                    image.Width * image.Height <= slide.Width * slide.Height * 0.82)
                    .OrderByDescending(image => image.Width * image.Height).FirstOrDefault();
                if (screenshot.Width == 0) continue;

                int x = Math.Max(screenshot.X - 10, slide.X);
                int y = Math.Max(screenshot.Y - 10, slide.Y);
                var region = new PdfCrop(x, y, Math.Min(screenshot.Right + 10, slide.Right) - x,
                    Math.Min(screenshot.Bottom + 10, slide.Bottom) - y);
                using var retryBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
                retryBudget.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    var rgb = await RenderPage(file, page.Number, PdfScanPage.MaxPixels, null, retryBudget.Token, region, cropBox: true);
                    if (DarkScreenshot.IncreaseContrast(rgb) is not { } contrast) continue;

                    retries++;
                    string? technicalLanguage = OcrLanguages.Split('+').Contains("eng") &&
                        slideBlocks.Any(block => PdfOcrBlocks.LooksLikeCode(block.Text)) ? "eng" : null;
                    var recovered = await Recognize(contrast, structured: true, retryBudget.Token,
                        pageSegmentation: 6, languages: technicalLanguage);
                    blocks.AddRange(PdfOcrBlocks.Parse(recovered, page, region, i));
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is PdfToolException or OperationCanceledException)
                {
                    logger?.LogDebug("Dark screenshot OCR skipped on page {Page} ({ErrorType})", page.Number, ex.GetType().Name);
                }
            }
            return blocks;
        }
        finally { ocrSlots.Release(); }
    }

    public Task<byte[]> Cover(FileInfo file, CancellationToken token) => RenderPage(file, 1, 480, "jpeg", token);

    internal Task<byte[]> SourceImage(FileInfo file, int page, PdfCrop crop, CancellationToken token) =>
        RenderPage(file, page, PdfScanPage.MaxPixels, "jpeg", token, crop, cropBox: true);

    private string OcrLanguages => configuration["PdfTools:OcrLanguages"] ?? "vie+eng";

    private async Task<string> Recognize(byte[] image, bool structured, CancellationToken token,
        int? pageSegmentation = null, string? languages = null)
    {
        var arguments = new List<string> { "stdin", "stdout", "-l", languages ?? OcrLanguages };
        if (configuration["PdfTools:TessdataPath"] is { Length: > 0 } dataPath)
        {
            arguments.Add("--tessdata-dir");
            arguments.Add(dataPath);
        }
        if (pageSegmentation is int mode)
            arguments.AddRange(["--psm", mode.ToString(CultureInfo.InvariantCulture)]);
        if (structured) arguments.Add("tsv");
        var bytes = await Run("TesseractPath", "tesseract", arguments, image,
            (structured ? 1024 : 256) * 1024, token);
        return Encoding.UTF8.GetString(bytes);
    }

    private Task<byte[]> RenderPage(FileInfo file, int page, int pixels, string? format, CancellationToken token,
        PdfCrop? crop = null, bool cropBox = false)
    {
        string number = page.ToString(CultureInfo.InvariantCulture);
        var args = new List<string> { "-f", number, "-l", number, "-scale-to", pixels.ToString(CultureInfo.InvariantCulture),
            "-singlefile" };
        if (format is not null) args.Add("-" + format);
        if (cropBox) args.Add("-cropbox");
        if (crop is PdfCrop box)
            args.AddRange(["-x", box.X.ToString(CultureInfo.InvariantCulture), "-y", box.Y.ToString(CultureInfo.InvariantCulture),
                "-W", box.Width.ToString(CultureInfo.InvariantCulture), "-H", box.Height.ToString(CultureInfo.InvariantCulture)]);
        args.Add(file.FullName);
        return Run("PopplerPath", "pdftoppm", args,
            null, (format == "jpeg" ? 1024 : 16 * 1024) * 1024, token);
    }

    private async Task<byte[]> Run(string setting, string program, IReadOnlyList<string> arguments,
        byte[]? input, int outputLimit, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var process = new Process();
        var info = process.StartInfo;
        info.FileName = configuration[$"PdfTools:{setting}"] ?? program;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = input is not null;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        // Pass runtime lookup paths, withhold application configuration from document tools.
        info.Environment.Clear();
        foreach (var name in new[] { "PATH", "SystemRoot", "WINDIR", "TEMP", "TMP", "TMPDIR", "TESSDATA_PREFIX", "LANG" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value) info.Environment[name] = value;
        }
        info.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        try { process.Start(); }
        catch (Win32Exception)
        {
            throw new PdfToolException($"{program} is not available. Check the server PDF tools configuration.");
        }

        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
        var write = input is null ? Task.CompletedTask : WriteInput(process, input, deadline.Token);
        try
        {
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            var stdout = process.StandardOutput.BaseStream;
            int count;
            while ((count = await stdout.ReadAsync(buffer, deadline.Token)) != 0)
            {
                if (output.Length + count > outputLimit) throw new PdfToolException("The PDF tool output exceeded its limit.");
                output.Write(buffer, 0, count);
            }
            await process.WaitForExitAsync(deadline.Token);
            if (process.ExitCode != 0)
                throw new PdfToolException($"{program} could not process this page. Check the PDF and server tool configuration.");
            await Task.WhenAll(stderr, write);
            return output.ToArray();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new PdfToolException($"{program} timed out on this page.");
        }
        catch (IOException)
        {
            throw new PdfToolException($"{program} stopped while processing this page.");
        }
        finally
        {
            deadline.Cancel();
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            try { await Task.WhenAll(stderr, write); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        }
    }

    private static async Task WriteInput(Process process, byte[] bytes, CancellationToken token)
    {
        await using var stdin = process.StandardInput.BaseStream;
        await stdin.WriteAsync(bytes, token);
    }
}

internal sealed class PdfToolException(string message) : Exception(message);
