using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using UniDocs.Models;
using UniDocs.Services;

namespace UniDocs.Tests;

public sealed class UploadRulesTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), "unidocs-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void AcceptsRealFilesOfEveryFormat()
    {
        Assert.Null(Check(TestFiles.Pdf("real"), ".pdf"));
        Assert.Null(Check(TestFiles.Zip("[Content_Types].xml", "word/document.xml"), ".docx"));
        Assert.Null(Check(TestFiles.Zip("[Content_Types].xml", "ppt/presentation.xml"), ".pptx"));
        Assert.Null(Check(TestFiles.Zip("[Content_Types].xml", "xl/workbook.xml"), ".xlsx"));
        Assert.Null(Check(TestFiles.Ole("WordDocument"), ".doc"));
        Assert.Null(Check(TestFiles.Ole("PowerPoint Document"), ".ppt"));
        Assert.Null(Check(TestFiles.Ole("Workbook"), ".xls"));
    }

    [Theory]
    [InlineData(".pdf")]
    [InlineData(".doc")]
    [InlineData(".docx")]
    [InlineData(".ppt")]
    [InlineData(".pptx")]
    [InlineData(".xls")]
    [InlineData(".xlsx")]
    [InlineData(".exe")]
    public void RejectsContentThatDoesNotMatchTheExtension(string extension)
    {
        Assert.NotNull(Check("<script>alert(1)</script>"u8.ToArray(), extension));
        Assert.NotNull(Check([], extension));
        if (extension != ".docx") Assert.NotNull(Check(TestFiles.Zip("[Content_Types].xml", "word/document.xml"), extension));
        if (extension != ".doc") Assert.NotNull(Check(TestFiles.Ole("WordDocument"), extension));
    }

    [Fact]
    public void RejectsMacrosAndDamagedFiles()
    {
        Assert.Contains("macros", Check(TestFiles.Zip("[Content_Types].xml", "word/document.xml", "word/vbaProject.bin"), ".docx"));
        Assert.Contains("macros", Check(TestFiles.Ole("WordDocument", "_VBA_PROJECT"), ".doc"));
        Assert.NotNull(Check("%PDF-1.7\nnothing else"u8.ToArray(), ".pdf"));
        var zip = TestFiles.Zip("[Content_Types].xml", "word/document.xml");
        Assert.NotNull(Check(zip[..(zip.Length / 2)], ".docx"));
    }

    [Fact]
    public void FindsLegacyStreamNamesAcrossReadBoundaries()
    {
        var file = new byte[300_000];
        TestFiles.Ole().CopyTo(file, 0);
        Encoding.Unicode.GetBytes("WordDocument\0").CopyTo(file, 128 * 1024 - 11);
        Assert.Null(Check(file, ".doc"));
    }

    [Fact]
    public void VipQuotaRestartsAtMidnightAndThenUsesCredits()
    {
        var evening = new DateTime(2026, 12, 5, 23, 59, 59);
        var user = new User { Credits = 1, VipExpirationDate = evening.AddDays(2) };
        for (int i = 0; i < DownloadQuota.VipDownloadsPerDay; i++) Assert.True(DownloadQuota.TryUse(user, evening));
        Assert.Equal(1, user.Credits);
        Assert.True(DownloadQuota.TryUse(user, evening));
        Assert.Equal(0, user.Credits);
        Assert.False(DownloadQuota.TryUse(user, evening));

        Assert.True(DownloadQuota.TryUse(user, evening.AddSeconds(1)));
        Assert.Equal(1, user.DailyDownloadCount);
    }

    [Fact]
    public void ExpiredVipUsesCreditsOnly()
    {
        var now = new DateTime(2026, 12, 5, 10, 0, 0);
        var user = new User { Credits = 1, VipExpirationDate = now };
        Assert.True(DownloadQuota.TryUse(user, now));
        Assert.Equal((0, 0), (user.Credits, user.DailyDownloadCount));
        Assert.False(DownloadQuota.TryUse(user, now));
    }

    [Fact]
    public void VietnamDayStartsAtSeventeenHoursUtc()
    {
        var midnight = new DateTime(2026, 12, 5, 17, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 5, 23, 59, 59), VietnamTime.FromUtc(midnight.AddSeconds(-1)));
        Assert.Equal(new DateTime(2026, 12, 6), VietnamTime.FromUtc(midnight));
        Assert.Equal("20261206000000", VnPaySettlement.FormatDate(midnight));
    }

    [Fact]
    public void SignInPausesPerAccountAndAddress()
    {
        var clock = new ManualClock();
        using var throttle = new LoginThrottle(clock);
        for (int i = 0; i < LoginThrottle.MaxFailures; i++) throttle.RecordFailure("a@x.vn", "1.1.1.1");
        Assert.True(throttle.IsPaused("A@X.vn ", "1.1.1.1"));
        Assert.False(throttle.IsPaused("a@x.vn", "2.2.2.2"));
        Assert.False(throttle.IsPaused("b@x.vn", "1.1.1.1"));
        clock.Now += LoginThrottle.Window;
        Assert.False(throttle.IsPaused("a@x.vn", "1.1.1.1"));
    }

    private string? Check(byte[] content, string extension)
    {
        File.WriteAllBytes(path, content);
        return UploadedFileCheck.FindProblem(new FileInfo(path), extension);
    }

    public void Dispose() => File.Delete(path);

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

internal static class TestFiles
{
    public static byte[] Pdf(string text)
    {
        using var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText(text, 12, new PdfPoint(40, 700), font);
        return builder.Build();
    }

    public static byte[] Zip(params string[] entries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
                writer.Write("<x/>");
            }
        }
        return output.ToArray();
    }

    public static byte[] Ole(params string[] streams) =>
    [
        0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[504],
        .. streams.SelectMany(name => Encoding.Unicode.GetBytes(name + "\0"))
    ];
}
