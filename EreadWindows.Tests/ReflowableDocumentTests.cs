using System.IO.Compression;
using System.Text;
using EreadWindows.Core.Documents;
using Xunit;

namespace EreadWindows.Tests;

public class ReflowableDocumentTests
{
    [Fact]
    public void SupportedReadingFormats_ClassifiesExtensionsAccurately()
    {
        Assert.Equal(ReadingDocumentKind.Pdf, SupportedReadingFormats.GetKind("book.pdf"));
        Assert.Equal(ReadingDocumentKind.Epub, SupportedReadingFormats.GetKind("novel.EPUB"));
        Assert.Equal(ReadingDocumentKind.Text, SupportedReadingFormats.GetKind("article.txt"));
        Assert.Equal(ReadingDocumentKind.Markdown, SupportedReadingFormats.GetKind("notes.md"));
        Assert.Equal(ReadingDocumentKind.Markdown, SupportedReadingFormats.GetKind("notes.markdown"));
        Assert.Equal(ReadingDocumentKind.None, SupportedReadingFormats.GetKind("paper.docx"));
        Assert.True(SupportedReadingFormats.IsReflowableFile("novel.epub"));
        Assert.False(SupportedReadingFormats.IsReflowableFile("book.pdf"));
    }

    [Fact]
    public void TextAndMarkdownLoader_RendersMarkdownHeadingsTocAndSanitizesLinks()
    {
        string md = """
            # Chapter One
            This is **bold** and *italic* with `inline_code`.

            > A quoted insight.

            - First item
            - [Safe](https://example.com) and [Bad](javascript:alert(1))

            ## Section Two
            Final paragraph.
            """;

        var (html, headings) = TextAndMarkdownLoader.ConvertMarkdownToHtml(md);

        Assert.Equal(2, headings.Count);
        Assert.Equal("Chapter One", headings[0].Title);
        Assert.Equal(0, headings[0].Depth);
        Assert.Equal("Section Two", headings[1].Title);
        Assert.Equal(1, headings[1].Depth);

        Assert.Contains("<strong>bold</strong>", html);
        Assert.Contains("<em>italic</em>", html);
        Assert.Contains("<code>inline_code</code>", html);
        Assert.Contains("<blockquote>", html);
        Assert.Contains("https://example.com", html);
        Assert.DoesNotContain("javascript:", html);
    }

    [Fact]
    public void TextAndMarkdownLoader_LoadsClipboardSnippetWithDerivedTitle()
    {
        var doc = TextAndMarkdownLoader.LoadFromClipboardText("The Economist Weekly Brief\n\nGlobal inflation eased slightly.");

        Assert.Equal(ReadingDocumentKind.Clipboard, doc.Kind);
        Assert.Null(doc.FilePath);
        Assert.Contains("The Economist", doc.Title);
        Assert.Single(doc.Chapters);
        Assert.Contains("Global inflation eased slightly.", doc.Chapters[0].BodyHtml);
    }

    [Fact]
    public void EpubDocumentLoader_LoadsEpub3ChaptersTocAndStreamsAssets()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"eread_test_{Guid.NewGuid():N}.epub");
        try
        {
            using (var zip = ZipFile.Open(tempPath, ZipArchiveMode.Create))
            {
                AddZipEntry(zip, "META-INF/container.xml", """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles>
                        <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                      </rootfiles>
                    </container>
                    """);

                AddZipEntry(zip, "OEBPS/content.opf", """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                      <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                        <dc:title>Sample English Reader</dc:title>
                        <dc:creator>Jane Author</dc:creator>
                      </metadata>
                      <manifest>
                        <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                        <item id="c1" href="text/ch1.xhtml" media-type="application/xhtml+xml"/>
                        <item id="c2" href="text/ch2.xhtml" media-type="application/xhtml+xml"/>
                        <item id="img1" href="images/cover.png" media-type="image/png"/>
                      </manifest>
                      <spine>
                        <itemref idref="c1"/>
                        <itemref idref="c2"/>
                      </spine>
                    </package>
                    """);

                AddZipEntry(zip, "OEBPS/nav.xhtml", """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                      <body>
                        <nav epub:type="toc">
                          <ol>
                            <li><a href="text/ch1.xhtml">Part 1: Beginning</a></li>
                            <li><a href="text/ch2.xhtml#sec2">Part 2: Climax</a></li>
                          </ol>
                        </nav>
                      </body>
                    </html>
                    """);

                AddZipEntry(zip, "OEBPS/text/ch1.xhtml", """
                    <html xmlns="http://www.w3.org/1999/xhtml">
                      <head><title>Ch1</title></head>
                      <body>
                        <h1>Opening</h1>
                        <script>alert('xss')</script>
                        <p>It was an ephemeral morning.</p>
                        <img src="../images/cover.png"/>
                      </body>
                    </html>
                    """);

                AddZipEntry(zip, "OEBPS/text/ch2.xhtml", """
                    <html xmlns="http://www.w3.org/1999/xhtml">
                      <body><h1 id="sec2">Second Chapter</h1><p>The storm passed.</p></body>
                    </html>
                    """);

                var imgEntry = zip.CreateEntry("OEBPS/images/cover.png");
                using var imgStream = imgEntry.Open();
                imgStream.Write([0x89, 0x50, 0x4E, 0x47]);
            }

            using var doc = EpubDocumentLoader.LoadFromFile(tempPath);

            Assert.Equal("Sample English Reader", doc.Title);
            Assert.Equal("Jane Author", doc.Author);
            Assert.Equal(2, doc.Chapters.Count);
            Assert.Equal(2, doc.TocItems.Count);
            Assert.Equal("Part 1: Beginning", doc.TocItems[0].Title);
            Assert.Equal(1, doc.TocItems[1].ChapterIndex);
            Assert.Equal("sec2", doc.TocItems[1].Anchor);

            Assert.Contains("ephemeral morning", doc.Chapters[0].BodyHtml);
            Assert.DoesNotContain("<script>", doc.Chapters[0].BodyHtml);

            var asset = doc.AssetResolver?.Invoke("OEBPS/images/cover.png");
            Assert.NotNull(asset);
            Assert.Equal("image/png", asset!.MimeType);
            Assert.Equal(4, asset.Bytes.Length);

            var resolved = doc.ResolveHref("ch2.xhtml#sec2", doc.Chapters[0].BaseAssetDir);
            Assert.NotNull(resolved);
            Assert.Equal(1, resolved!.Value.ChapterIndex);
            Assert.Equal("sec2", resolved.Value.Anchor);

            string html = ReflowableHtmlShellBuilder.BuildChapterHtml(doc, 0, darkMode: true, zoomPercent: 120);
            Assert.Contains("class=\"eread-dark\"", html);
            Assert.Contains("<base href=\"/reader/doc/", html);
            Assert.Contains("下一章", html);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static void AddZipEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}

