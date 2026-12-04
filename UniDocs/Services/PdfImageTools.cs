using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace UniDocs.Services;

public sealed class PdfImageTools(IConfiguration configuration)
{
    private readonly SemaphoreSlim ocrSlots = new(2);

    public async Task<string> ReadPage(FileInfo file, int page, CancellationToken token)
    {
        if (!ocrSlots.Wait(0)) throw new PdfToolException("The OCR reader is busy. Try again shortly.");
        try
        {
            var image = await RenderPage(file, page, 2400, "png", token);
            var arguments = new List<string> { "stdin", "stdout", "-l",
                configuration["PdfTools:OcrLanguages"] ?? "vie+eng" };
            if (configuration["PdfTools:TessdataPath"] is { Length: > 0 } dataPath)
            {
                arguments.Add("--tessdata-dir");
                arguments.Add(dataPath);
            }
            var bytes = await Run("TesseractPath", "tesseract", arguments, image, 256 * 1024, token);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { ocrSlots.Release(); }
    }

    public Task<byte[]> Cover(FileInfo file, CancellationToken token) => RenderPage(file, 1, 480, "jpeg", token);

    private Task<byte[]> RenderPage(FileInfo file, int page, int pixels, string format, CancellationToken token)
    {
        string number = page.ToString(CultureInfo.InvariantCulture);
        return Run("PopplerPath", "pdftoppm",
            ["-f", number, "-l", number, "-scale-to", pixels.ToString(CultureInfo.InvariantCulture),
                "-singlefile", "-" + format, file.FullName],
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
