using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace EreadWindows.Core.Documents;

/// <summary>
/// Loads local .txt / .md files and clipboard text snippets into clean reflowable HTML documents.
/// </summary>
public static class TextAndMarkdownLoader
{
    private static readonly Regex HeadingRegex = new(@"^(#{1,6})\s+(.+?)\s*#*$", RegexOptions.Compiled);
    private static readonly Regex UnorderedListRegex = new(@"^\s*[-*+]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex OrderedListRegex = new(@"^\s*\d+[.)]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex HorizontalRuleRegex = new(@"^\s*(?:---+|\*\*\*+|___+)\s*$", RegexOptions.Compiled);
    private static readonly Regex InlineCodeRegex = new(@"`([^`]+)`", RegexOptions.Compiled);
    private static readonly Regex InlineImageRegex = new(@"!\[([^\]]*)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)", RegexOptions.Compiled);
    private static readonly Regex InlineLinkRegex = new(@"\[([^\]]+)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)", RegexOptions.Compiled);
    private static readonly Regex BoldRegex = new(@"\*\*(.+?)\*\*|__(.+?)__", RegexOptions.Compiled);
    private static readonly Regex ItalicRegex = new(@"(?<!\*)\*(?!\s)(.+?)(?<!\s)\*(?!\*)|(?<!\w)_(?!\s)(.+?)(?<!\s)_(?!\w)", RegexOptions.Compiled);
    private static readonly Regex StrikeRegex = new(@"~~(.+?)~~", RegexOptions.Compiled);

    public static LoadedReflowableDocument LoadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("文档文件不存在。", filePath);
        }

        string rawText = ReadFileTextAutoEncoding(filePath);
        string title = Path.GetFileNameWithoutExtension(filePath);
        var kind = SupportedReadingFormats.GetKind(filePath);
        if (kind == ReadingDocumentKind.Markdown)
        {
            return BuildMarkdownDocument(rawText, title, filePath);
        }

        return BuildPlainTextDocument(rawText, title, filePath, ReadingDocumentKind.Text);
    }

    public static LoadedReflowableDocument LoadFromClipboardText(string rawText, string? customTitle = null)
    {
        string trimmed = (rawText ?? string.Empty).Trim();
        string title = !string.IsNullOrWhiteSpace(customTitle)
            ? customTitle.Trim()
            : DeriveTitleFromSnippet(trimmed);

        return BuildPlainTextDocument(trimmed, title, filePath: null, ReadingDocumentKind.Clipboard);
    }

    public static string ConvertPlainTextToHtml(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return "<p class=\"eread-empty\">（内容为空）</p>";
        }

        string normalized = rawText.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);

        var blocks = Regex.Split(normalized.Trim(), @"\n{2,}");
        var sb = new StringBuilder(normalized.Length + 256);

        // If the entire document has no blank lines but multiple newline-separated paragraphs,
        // treat each non-empty line as its own paragraph for better readability.
        if (blocks.Length == 1 && normalized.Contains('\n'))
        {
            string[] lines = normalized.Split('\n');
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                sb.Append("<p>");
                sb.Append(WebUtility.HtmlEncode(line));
                sb.Append("</p>\n");
            }
            return sb.ToString();
        }

        foreach (string rawBlock in blocks)
        {
            string block = rawBlock.Trim();
            if (block.Length == 0) continue;

            string[] lines = block.Split('\n');
            sb.Append("<p>");
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append("<br/>");
                }
                sb.Append(WebUtility.HtmlEncode(lines[i].Trim()));
            }
            sb.Append("</p>\n");
        }

        return sb.ToString();
    }

    public static (string Html, List<ReadingTocItem> Headings) ConvertMarkdownToHtml(string rawMarkdown)
    {
        var headings = new List<ReadingTocItem>();
        if (string.IsNullOrWhiteSpace(rawMarkdown))
        {
            return ("<p class=\"eread-empty\">（内容为空）</p>", headings);
        }

        string normalized = rawMarkdown.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');

        var sb = new StringBuilder(normalized.Length + 512);
        var paraLines = new List<string>();
        bool inCodeBlock = false;
        var codeLines = new List<string>();
        bool inUl = false;
        bool inOl = false;
        bool inQuote = false;
        int headingSeq = 0;

        void FlushParagraph()
        {
            if (paraLines.Count == 0) return;
            sb.Append("<p>");
            for (int i = 0; i < paraLines.Count; i++)
            {
                if (i > 0) sb.Append("<br/>");
                sb.Append(RenderMarkdownInline(paraLines[i]));
            }
            sb.Append("</p>\n");
            paraLines.Clear();
        }

        void CloseLists()
        {
            if (inUl)
            {
                sb.Append("</ul>\n");
                inUl = false;
            }
            if (inOl)
            {
                sb.Append("</ol>\n");
                inOl = false;
            }
        }

        void CloseQuote()
        {
            if (inQuote)
            {
                sb.Append("</blockquote>\n");
                inQuote = false;
            }
        }

        foreach (string line in lines)
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                CloseLists();
                CloseQuote();
                if (!inCodeBlock)
                {
                    inCodeBlock = true;
                    codeLines.Clear();
                }
                else
                {
                    sb.Append("<pre><code>");
                    sb.Append(WebUtility.HtmlEncode(string.Join("\n", codeLines)));
                    sb.Append("</code></pre>\n");
                    inCodeBlock = false;
                    codeLines.Clear();
                }
                continue;
            }

            if (inCodeBlock)
            {
                codeLines.Add(line);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                CloseLists();
                CloseQuote();
                continue;
            }

            if (HorizontalRuleRegex.IsMatch(line))
            {
                FlushParagraph();
                CloseLists();
                CloseQuote();
                sb.Append("<hr/>\n");
                continue;
            }

            var headingMatch = HeadingRegex.Match(line);
            if (headingMatch.Success)
            {
                FlushParagraph();
                CloseLists();
                CloseQuote();
                int level = headingMatch.Groups[1].Length;
                string headingText = headingMatch.Groups[2].Value.Trim();
                string anchorId = $"md-h-{++headingSeq}";
                headings.Add(new ReadingTocItem(
                    Title: StripMarkdownInlineMarkers(headingText),
                    ChapterIndex: 0,
                    Anchor: anchorId,
                    Depth: Math.Max(0, level - 1)));
                sb.Append($"<h{level} id=\"{anchorId}\">");
                sb.Append(RenderMarkdownInline(headingText));
                sb.Append($"</h{level}>\n");
                continue;
            }

            string trimmedStart = line.TrimStart();
            if (trimmedStart.StartsWith(">", StringComparison.Ordinal))
            {
                FlushParagraph();
                CloseLists();
                if (!inQuote)
                {
                    sb.Append("<blockquote>");
                    inQuote = true;
                }
                string quoteContent = trimmedStart.Length > 1 ? trimmedStart.Substring(1).TrimStart() : string.Empty;
                if (quoteContent.Length > 0)
                {
                    sb.Append("<p>");
                    sb.Append(RenderMarkdownInline(quoteContent));
                    sb.Append("</p>\n");
                }
                continue;
            }

            CloseQuote();

            var ulMatch = UnorderedListRegex.Match(line);
            if (ulMatch.Success)
            {
                FlushParagraph();
                if (inOl)
                {
                    sb.Append("</ol>\n");
                    inOl = false;
                }
                if (!inUl)
                {
                    sb.Append("<ul>\n");
                    inUl = true;
                }
                sb.Append("<li>");
                sb.Append(RenderMarkdownInline(ulMatch.Groups[1].Value.Trim()));
                sb.Append("</li>\n");
                continue;
            }

            var olMatch = OrderedListRegex.Match(line);
            if (olMatch.Success)
            {
                FlushParagraph();
                if (inUl)
                {
                    sb.Append("</ul>\n");
                    inUl = false;
                }
                if (!inOl)
                {
                    sb.Append("<ol>\n");
                    inOl = true;
                }
                sb.Append("<li>");
                sb.Append(RenderMarkdownInline(olMatch.Groups[1].Value.Trim()));
                sb.Append("</li>\n");
                continue;
            }

            CloseLists();
            paraLines.Add(line.Trim());
        }

        if (inCodeBlock)
        {
            sb.Append("<pre><code>");
            sb.Append(WebUtility.HtmlEncode(string.Join("\n", codeLines)));
            sb.Append("</code></pre>\n");
        }
        FlushParagraph();
        CloseLists();
        CloseQuote();

        return (sb.ToString(), headings);
    }

    private static LoadedReflowableDocument BuildPlainTextDocument(
        string rawText,
        string title,
        string? filePath,
        ReadingDocumentKind kind)
    {
        string bodyHtml = ConvertPlainTextToHtml(rawText);
        var chapter = new ReadingChapter(
            Index: 0,
            Title: title,
            SourceHref: "document.txt",
            BodyHtml: bodyHtml,
            BaseAssetDir: string.Empty);

        return new LoadedReflowableDocument(
            documentId: Guid.NewGuid().ToString("N")[..12],
            kind: kind,
            filePath: filePath,
            title: title,
            author: null,
            chapters: [chapter],
            tocItems: []);
    }

    private static LoadedReflowableDocument BuildMarkdownDocument(
        string rawMarkdown,
        string title,
        string filePath)
    {
        var (bodyHtml, headings) = ConvertMarkdownToHtml(rawMarkdown);
        var chapter = new ReadingChapter(
            Index: 0,
            Title: title,
            SourceHref: "document.md",
            BodyHtml: bodyHtml,
            BaseAssetDir: string.Empty);

        return new LoadedReflowableDocument(
            documentId: Guid.NewGuid().ToString("N")[..12],
            kind: ReadingDocumentKind.Markdown,
            filePath: filePath,
            title: title,
            author: null,
            chapters: [chapter],
            tocItems: headings);
    }

    private static string RenderMarkdownInline(string text)
    {
        // Stash inline code spans before HTML encoding/formatting so code stays untouched
        var codeSpans = new List<string>();
        string withPlaceholders = InlineCodeRegex.Replace(text, m =>
        {
            int idx = codeSpans.Count;
            codeSpans.Add($"<code>{WebUtility.HtmlEncode(m.Groups[1].Value)}</code>");
            return $"\u0001CODE{idx}\u0002";
        });

        string encoded = WebUtility.HtmlEncode(withPlaceholders);

        encoded = InlineImageRegex.Replace(encoded, m =>
        {
            string alt = m.Groups[1].Value;
            string src = SanitizeUrl(m.Groups[2].Value);
            return string.IsNullOrEmpty(src)
                ? alt
                : $"<img src=\"{src}\" alt=\"{alt}\" />";
        });

        encoded = InlineLinkRegex.Replace(encoded, m =>
        {
            string label = m.Groups[1].Value;
            string href = SanitizeUrl(m.Groups[2].Value);
            return string.IsNullOrEmpty(href)
                ? label
                : $"<a href=\"{href}\" target=\"_blank\" rel=\"noopener noreferrer\">{label}</a>";
        });

        encoded = BoldRegex.Replace(encoded, m =>
        {
            string inner = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            return $"<strong>{inner}</strong>";
        });

        encoded = ItalicRegex.Replace(encoded, m =>
        {
            string inner = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            return $"<em>{inner}</em>";
        });

        encoded = StrikeRegex.Replace(encoded, m => $"<del>{m.Groups[1].Value}</del>");

        for (int i = 0; i < codeSpans.Count; i++)
        {
            encoded = encoded.Replace($"\u0001CODE{i}\u0002", codeSpans[i], StringComparison.Ordinal);
        }

        return encoded;
    }

    private static string SanitizeUrl(string rawEncodedUrl)
    {
        string decoded = WebUtility.HtmlDecode(rawEncodedUrl).Trim();
        if (decoded.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            decoded.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            decoded.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        return WebUtility.HtmlEncode(decoded);
    }

    private static string StripMarkdownInlineMarkers(string text)
    {
        string s = InlineLinkRegex.Replace(text, "$1");
        s = InlineCodeRegex.Replace(s, "$1");
        s = s.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("~~", string.Empty, StringComparison.Ordinal);
        return s.Trim();
    }

    private static string DeriveTitleFromSnippet(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "剪贴板精读";
        }

        string firstLine = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0) ?? "剪贴板精读";

        if (firstLine.Length > 28)
        {
            firstLine = firstLine.Substring(0, 28).TrimEnd() + "…";
        }

        return $"剪贴板 · {firstLine}";
    }

    private static string ReadFileTextAutoEncoding(string filePath)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        // UTF-8 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        // UTF-16 LE BOM
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        // UTF-16 BE BOM
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        // Strict UTF-8 validation first; fall back to GB18030/default if invalid UTF-8
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding("GB18030").GetString(bytes);
            }
            catch
            {
                return Encoding.UTF8.GetString(bytes);
            }
        }
    }
}

