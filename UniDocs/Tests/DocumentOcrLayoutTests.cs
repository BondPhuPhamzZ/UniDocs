using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;
using UniDocs.Services;
using Xunit;

namespace UniDocs.Tests;

public sealed class DocumentOcrLayoutTests
{
    private static readonly byte[] Pixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC");

    [Fact]
    public void RecognizesSlideBandsButKeepsAnOrdinaryScanWhole()
    {
        var writer = new PdfDocumentBuilder();
        var slideGrid = writer.AddPage(800, 600);
        foreach (var rectangle in new[]
        {
            new PdfRectangle(0, 550, 400, 592),
            new PdfRectangle(400, 550, 800, 592),
            new PdfRectangle(0, 250, 400, 292)
        })
            slideGrid.AddPng(Pixel, rectangle);
        var plainScan = writer.AddPage(800, 600);
        plainScan.AddPng(Pixel, new PdfRectangle(10, 10, 790, 590));

        using var pdf = PdfDocument.Open(writer.Build());
        var layout = PdfScanPage.From(pdf.GetPage(1));
        Assert.True(layout.HasSlideGrid);
        Assert.Equal(new PdfCrop(1200, 900, 1200, 900), layout.GetSlide(4));
        Assert.False(PdfScanPage.From(pdf.GetPage(2)).HasSlideGrid);
    }

    [Fact]
    public void TsvPreservesSeparateBlocksAndOffsetsAndFlagsUncertainText()
    {
        const string tsv = """
            level	page_num	block_num	par_num	line_num	word_num	left	top	width	height	conf	text
            5	1	1	1	1	1	20	30	150	22	96.34	ListResponses()
            5	1	1	1	2	1	55	70	125	22	98.10	WillAttend
            5	1	1	1	2	2	220	70	20	22	89.00	==
            5	1	1	1	2	3	270	70	45	22	93.00	true
            5	1	2	1	1	1	80	165	20	25	29.00	EỊ
            5	1	2	1	1	2	101	165	25	25	33.00	#2
            """;
        var page = new PdfScanPage(10, 2400, 1800, HasSlideGrid: true);
        var blocks = PdfOcrBlocks.Parse(tsv, page, page.GetSlide(2), 2);

        Assert.Collection(blocks, code =>
        {
            Assert.Equal(2, code.SlidePosition);
            Assert.StartsWith("ListResponses()\n", code.Text);
            Assert.Matches(@"\n\s+WillAttend\s+==\s+true$", code.Text);
            Assert.False(code.NeedsVerification);
            Assert.Equal(new PdfCrop(1202, 12, 331, 98), code.Crop);
        }, noise =>
        {
            Assert.True(noise.NeedsVerification);
            Assert.DoesNotContain("ListResponses", noise.Text);
        });
    }

    [Fact]
    public void ReaderPrioritizesReliableSourceWhenBothMatch()
    {
        Passage[] sources =
        [
            new("Page 10, upper right", "ListResponses") { Page = 10, NeedsVerification = true },
            new("Page 10, upper left", "ListResponses") { Page = 10 }
        ];

        Assert.Equal("Page 10, upper left", DocumentPassages.Retrieve(sources, "ListResponses").First().Source);
        Assert.False(Assert.Single(DocumentPassages.Retrieve(sources, "")).NeedsVerification);
    }

    [Fact]
    public void AdjacentCodeLinesStayTogetherAndKeepTheirPunctuation()
    {
        const string tsv = """
            5	1	1	1	1	1	120	100	220	24	95	ListResponses()
            5	1	2	1	1	1	120	129	9	16	90	{
            5	1	3	1	1	1	160	164	250	23	97	return View(r.WillAttend == true);
            5	1	4	1	1	1	120	191	9	16	90	}
            5	1	5	1	1	1	120	310	200	20	95	Another paragraph
            """;
        var page = new PdfScanPage(10, 2400, 1800, HasSlideGrid: true);
        var blocks = PdfOcrBlocks.Parse(tsv, page, page.GetSlide(1), 1);
        Assert.Equal(2, blocks.Count);
        Assert.Matches(@"^ListResponses\(\)\n\{\n +return View\(r\.WillAttend == true\);\n\}$", blocks[0].Text);
    }

    [Fact]
    public void EnglishTermsMatchAnIdentifierWithoutChangingTheRequestedPage()
    {
        Passage[] sources =
        [
            new("Page 10, upper right", "Name: ListResponses.cshtml") { Page = 10 },
            new("Page 10, upper left", "return View(Repository.Responses.Where(r => r.WillAttend == true));") { Page = 10 },
            new("Page 11, upper left", "return View(Repository.Responses.Where(r => r.WillAttend == true));") { Page = 11 }
        ];

        var match = Assert.Single(DocumentRetrieval.Select(sources, "Hiện khách xác nhận ở trang 10",
            "attend true page 11"));
        Assert.Equal("Page 10, upper left", match.Source);
    }

    [Fact]
    public void OneSharedVietnameseWordIsInsufficientForALongerQuestion()
    {
        const string question = "Làm sao để chỉ hiển thị khách xác nhận tham dự?";
        Passage[] distractor = [new("Page 15", "Tạo một trang gửi thư mời đến dự buổi họp.")];
        Passage[] answer = [new("Page 10", "Chỉ hiển thị khách đã xác nhận tham dự.")];

        Assert.False(DocumentRetrieval.HasStrongMatch(question, distractor));
        Assert.True(DocumentRetrieval.HasStrongMatch(question, answer));
        Assert.True(DocumentRetrieval.HasStrongMatch("Tóm tắt trang 10", answer));
    }

    [Theory]
    [InlineData("Tóm tắt trang 10 của tài liệu")]
    [InlineData("Hãy tóm tắt nội dung trang 10 của tài liệu này.")]
    [InlineData("Please summarize page 10 of this document.")]
    [InlineData("Bạn có thể tóm tắt trang 10 của tài liệu này không?")]
    [InlineData("tom tat trang 10 cua tai lieu")]
    public void PageOverviewDoesNotSearchForTheInstructionWords(string question)
    {
        Passage[] chunks =
        [
            new("Page 10, upper left", "ListResponses filters invited guests.") { Page = 10 },
            new("Page 10, lower left", "The view shows names and phone numbers.") { Page = 10 },
            new("Page 11", "Validation checks required data.") { Page = 11 }
        ];

        Assert.True(DocumentRetrieval.IsOverview(question));
        var sources = DocumentPassages.Retrieve(chunks, question);
        Assert.Equal(2, sources.Count);
        Assert.All(sources, passage => Assert.Equal(10, passage.Page));
    }

    [Fact]
    public void SummaryWithAnExplicitTopicStillSearchesForRelevantEvidence()
    {
        Passage[] chunks =
        [
            new("Page 10, upper left", "ListResponses filters invited guests.") { Page = 10 },
            new("Page 10, lower left", "Validation checks required data.") { Page = 10 }
        ];

        const string question = "Tóm tắt validation ở trang 10 của tài liệu";
        Assert.True(DocumentRetrieval.IsSummary(question));
        Assert.False(DocumentRetrieval.IsOverview(question));
        Assert.Equal("Page 10, lower left", Assert.Single(DocumentPassages.Retrieve(chunks, question)).Source);
    }

    [Fact]
    public void DarkScreenshotContrastPreservesImageDimensionsAndSkipsLightOrInvalidData()
    {
        byte[] dark = [.. "P6\n3 1\n255\n"u8, 35, 35, 35, 20, 65, 130, 126, 221, 207];
        byte[] light = [.. "P6\n3 1\n255\n"u8, 255, 255, 255, 220, 220, 220, 0, 0, 0];
        byte[] expected = [.. "P5\n3 1\n255\n"u8, 255, 213, 0];
        Assert.Equal(expected, DarkScreenshot.IncreaseContrast(dark));
        Assert.Null(DarkScreenshot.IncreaseContrast(light));
        Assert.Null(DarkScreenshot.IncreaseContrast(dark[..^1]));
    }
}
