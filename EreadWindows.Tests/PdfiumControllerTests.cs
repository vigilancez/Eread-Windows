using System.Text;
using EreadWindows.Core.Models;
using EreadWindows.Core.Pdf;
using Xunit;

namespace EreadWindows.Tests;

public class PdfiumControllerTests
{
    [Fact]
    public async Task PdfiumController_OpensRendersSelectsWordRangeRegionAndContext()
    {
        string tmpPdf = Path.Combine(Path.GetTempPath(), $"eread_test_{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(tmpPdf, BuildMinimalSinglePagePdf());

            using var controller = new PdfiumDocumentController();
            var openResult = await controller.OpenAsync(tmpPdf);

            Assert.Equal(1, openResult.PageCount);
            Assert.Single(openResult.PageDimensions);
            Assert.Equal(612, Math.Round(openResult.PageDimensions[0].WidthPt));
            Assert.Equal(792, Math.Round(openResult.PageDimensions[0].HeightPt));

            // 1. Render page to BGRA32 and verify non-white ink pixels exist
            var rendered = await controller.RenderPageAsync(0, 612);
            Assert.NotNull(rendered);
            Assert.Equal(612, rendered!.WidthPx);
            Assert.Equal(792, rendered.HeightPx);
            bool hasNonWhitePixel = false;
            for (int i = 0; i < rendered.BgraBytes.Length; i += 4)
            {
                if (rendered.BgraBytes[i] < 240 || rendered.BgraBytes[i + 1] < 240 || rendered.BgraBytes[i + 2] < 240)
                {
                    hasNonWhitePixel = true;
                    break;
                }
            }
            Assert.True(hasNonWhitePixel, "Rendered PDF bitmap should contain black text pixels on white background.");

            // 2. Coordinate conversion check:
            // Text is placed at PDFium bottom-left y=700, font size 14 -> top-left y is around 792 - 705 = 87pt!
            var wordSelection = await controller.SelectWordAtAsync(0, new PdfPointPt(84, 87));
            Assert.NotNull(wordSelection);
            Assert.Equal("Modern", wordSelection!.SelectedText);
            Assert.True(wordSelection.IsWord);
            Assert.NotEmpty(wordSelection.HighlightBoundsPt);
            // Highlight rect must be near top of page (top-left Y ~ 75..98), NOT flipped near bottom (~700)!
            Assert.InRange(wordSelection.HighlightBoundsPt[0].Top, 65, 105);
            Assert.Contains("consensus", wordSelection.ContextText);

            // 3. Streaming character range selection
            var rangeSelection = await controller.SelectCharRangeAsync(0, 0, 17);
            Assert.NotNull(rangeSelection);
            Assert.Contains("Modern distributed", rangeSelection!.SelectedText);
            Assert.NotEmpty(rangeSelection.HighlightBoundsPt);

            // 4. Alt rectangular region selection around first line
            var regionSelection = await controller.SelectRegionAsync(0, new PdfRectPt(65, 70, 520, 105));
            Assert.NotNull(regionSelection);
            Assert.Contains("distributed", regionSelection!.SelectedText);
            Assert.NotEmpty(regionSelection.HighlightBoundsPt);
        }
        finally
        {
            if (File.Exists(tmpPdf)) File.Delete(tmpPdf);
        }
    }

    [Fact]
    public void ApplyDarkReadingTransform_MapsPaperAndTextAndPreservesHue()
    {
        // BGRA pixels: [0]=white paper, [1]=black ink, [2]=dark blue link (R=0,G=0,B=160)
        byte[] pixels =
        {
            255, 255, 255, 255,
            0, 0, 0, 255,
            160, 0, 0, 255
        };

        PdfiumDocumentController.ApplyDarkReadingTransform(pixels);

        // White -> dark slate paper (#181B22 -> B=34, G=27, R=24)
        Assert.Equal(34, pixels[0]);
        Assert.Equal(27, pixels[1]);
        Assert.Equal(24, pixels[2]);
        Assert.Equal(255, pixels[3]);

        // Black -> soft off-white text (#D8DEE9 -> B=233, G=222, R=216)
        Assert.Equal(233, pixels[4]);
        Assert.Equal(222, pixels[5]);
        Assert.Equal(216, pixels[6]);

        // Dark blue -> lighter blue (blue channel still strictly dominates red and green)
        Assert.True(pixels[8] > pixels[9] + 100 && pixels[8] > pixels[10] + 100,
            $"Blue hue should be preserved, got B={pixels[8]}, G={pixels[9]}, R={pixels[10]}");
    }

    [Fact]
    public async Task PdfiumController_RenderPageDarkMode_ProducesDarkBackgroundWithLightText()
    {
        string tmpPdf = Path.Combine(Path.GetTempPath(), $"eread_dark_test_{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(tmpPdf, BuildMinimalSinglePagePdf());
            using var controller = new PdfiumDocumentController();
            await controller.OpenAsync(tmpPdf);

            var darkRendered = await controller.RenderPageAsync(0, 612, darkMode: true);
            Assert.NotNull(darkRendered);
            // Corner pixel (0,0) should be dark paper (#181B22)
            Assert.Equal(34, darkRendered!.BgraBytes[0]);
            Assert.Equal(27, darkRendered.BgraBytes[1]);
            Assert.Equal(24, darkRendered.BgraBytes[2]);

            // Text pixels should be bright (> 150)
            bool hasBrightTextPixel = false;
            for (int i = 0; i < darkRendered.BgraBytes.Length; i += 4)
            {
                if (darkRendered.BgraBytes[i] > 150 && darkRendered.BgraBytes[i + 1] > 150 && darkRendered.BgraBytes[i + 2] > 150)
                {
                    hasBrightTextPixel = true;
                    break;
                }
            }
            Assert.True(hasBrightTextPixel, "Dark-mode rendered PDF should contain bright text pixels.");
        }
        finally
        {
            if (File.Exists(tmpPdf)) File.Delete(tmpPdf);
        }
    }

    [Fact]
    public async Task PdfiumController_OpensUnicodeChinesePathWithMemoryMappingAndReleasesFileCleanly()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"测试目录_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        string unicodePdf = Path.Combine(tmpDir, "英文原版书_测试.pdf");
        try
        {
            File.WriteAllBytes(unicodePdf, BuildMinimalSinglePagePdf());

            using (var controller = new PdfiumDocumentController())
            {
                var openResult = await controller.OpenAsync(unicodePdf);
                Assert.Equal(1, openResult.PageCount);

                var rendered = await controller.RenderPageAsync(0, 612);
                Assert.NotNull(rendered);

                var wordSelection = await controller.SelectWordAtAsync(0, new PdfPointPt(84, 87));
                Assert.NotNull(wordSelection);
                Assert.Equal("Modern", wordSelection!.SelectedText);
            }

            // Verify all MemoryMappedFile & FileStream handles were released cleanly on Dispose
            File.Delete(unicodePdf);
            Assert.False(File.Exists(unicodePdf));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static byte[] BuildMinimalSinglePagePdf()
    {
        const string streamContent =
            "BT /F1 14 Tf 72 700 Td (Modern distributed systems rely on consensus algorithms.) Tj ET\n";

        var objects = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n",
            $"4 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(streamContent)} >>\nstream\n{streamContent}endstream\nendobj\n",
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n"
        };

        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        foreach (var obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(obj);
        }

        int xrefPos = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Count + 1}\n");
        sb.Append("0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
        {
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        }
        sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}

