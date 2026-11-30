using System.Text;
using System.Text.RegularExpressions;

namespace EreadWindows.Core.Ai;

/// <summary>
/// Builds structured prompts for Gemini Web and extracts clean OCR context around a selection.
/// Faithfully ported from Android GeminiPromptBuilder.kt.
/// </summary>
public static class GeminiPromptBuilder
{
    private static readonly Regex HyphenLineBreakRegex = new(@"([A-Za-z])-\n([A-Za-z])", RegexOptions.Compiled);
    private static readonly Regex ParagraphBreakRegex = new(@"\n{2,}", RegexOptions.Compiled);
    private static readonly Regex MultiSpaceRegex = new(@"[ \t]{2,}", RegexOptions.Compiled);

    /// <summary>
    /// Cleans common OCR text artifacts (soft hyphens across line breaks, erratic line breaks,
    /// multiple spaces) while keeping paragraph breaks readable.
    /// </summary>
    public static string CleanOcrText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string s = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
        s = HyphenLineBreakRegex.Replace(s, "$1$2");
        s = ParagraphBreakRegex.Replace(s, "\u0000");
        s = s.Replace("\n", " ", StringComparison.Ordinal);
        s = s.Replace("\u0000", "\n\n", StringComparison.Ordinal);
        s = MultiSpaceRegex.Replace(s, " ");
        return s.Trim();
    }

    /// <summary>
    /// Strips leading/trailing punctuation from a tapped word while keeping internal hyphens
    /// and apostrophes (e.g. "state-of-the-art", "don't").
    /// </summary>
    public static string CleanTappedWord(string raw)
    {
        string normalized = CleanOcrText(raw);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        int start = 0;
        int end = normalized.Length - 1;
        while (start <= end && !char.IsLetterOrDigit(normalized[start]) && normalized[start] != '\'' && normalized[start] != '-')
        {
            start++;
        }
        while (end >= start && !char.IsLetterOrDigit(normalized[end]) && normalized[end] != '\'' && normalized[end] != '-')
        {
            end--;
        }

        string trimmed = start > end
            ? string.Empty
            : normalized.Substring(start, end - start + 1).Trim('-', '\'');

        return string.IsNullOrWhiteSpace(trimmed) ? normalized.Trim() : trimmed;
    }

    /// <summary>
    /// Extracts a clean surrounding paragraph/context snippet from <paramref name="pageText"/> around
    /// <paramref name="startIndex"/>..<paramref name="endIndex"/>.
    /// </summary>
    public static string ExtractSurroundingContext(
        string pageText,
        int startIndex,
        int endIndex,
        string fallbackSelectedText,
        int windowChars = 260)
    {
        if (string.IsNullOrWhiteSpace(pageText))
        {
            return string.Empty;
        }

        var span = ResolveSpan(pageText, startIndex, endIndex, fallbackSelectedText);
        if (span is null)
        {
            return string.Empty;
        }

        var (resolvedStart, resolvedEnd) = span.Value;

        int rawLeftBound = Math.Max(0, resolvedStart - windowChars);
        int rawRightBound = Math.Min(pageText.Length, resolvedEnd + windowChars);

        // Check for paragraph breaks (\n\n) between rawLeftBound and resolvedStart
        int searchLeftFrom = Math.Min(resolvedStart, pageText.Length - 1);
        int paragraphStart = searchLeftFrom >= 0
            ? pageText.LastIndexOf("\n\n", searchLeftFrom, StringComparison.Ordinal)
            : -1;
        int effectiveLeft = paragraphStart >= rawLeftBound && paragraphStart < resolvedStart
            ? paragraphStart + 2
            : SnapLeftToSentenceOrWord(pageText, rawLeftBound, resolvedStart);

        // Check for paragraph breaks (\n\n) between resolvedEnd and rawRightBound
        int searchRightFrom = Math.Min(resolvedEnd, pageText.Length);
        int paragraphEnd = searchRightFrom < pageText.Length
            ? pageText.IndexOf("\n\n", searchRightFrom, StringComparison.Ordinal)
            : -1;
        int effectiveRight = paragraphEnd >= resolvedEnd && paragraphEnd <= rawRightBound
            ? paragraphEnd
            : SnapRightToSentenceOrWord(pageText, resolvedEnd, rawRightBound);

        if (effectiveLeft >= effectiveRight)
        {
            return string.Empty;
        }

        return CleanOcrText(pageText.Substring(effectiveLeft, effectiveRight - effectiveLeft));
    }

    private static (int Start, int End)? ResolveSpan(
        string pageText,
        int startIndex,
        int endIndex,
        string fallbackSelectedText)
    {
        int lo = Math.Min(startIndex, endIndex);
        int hi = Math.Max(startIndex, endIndex);

        if (lo >= 0 && lo <= pageText.Length && hi >= lo && hi <= pageText.Length && hi > lo)
        {
            string slice = pageText.Substring(lo, hi - lo);
            string normSlice = StripWhitespace(slice);
            string normSelected = StripWhitespace(fallbackSelectedText);
            if (normSelected.Length == 0 ||
                normSlice.Equals(normSelected, StringComparison.OrdinalIgnoreCase) ||
                normSlice.Contains(normSelected, StringComparison.OrdinalIgnoreCase) ||
                normSelected.Contains(normSlice, StringComparison.OrdinalIgnoreCase))
            {
                return (lo, hi);
            }
        }

        string cleanedQuery = fallbackSelectedText.Trim();
        if (cleanedQuery.Length > 0)
        {
            int exactIdx = pageText.IndexOf(cleanedQuery, StringComparison.OrdinalIgnoreCase);
            if (exactIdx >= 0)
            {
                return (exactIdx, exactIdx + cleanedQuery.Length);
            }

            string prefix = (cleanedQuery.Length > 24 ? cleanedQuery.Substring(0, 24) : cleanedQuery).Trim();
            if (prefix.Length >= 3)
            {
                int prefixIdx = pageText.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                if (prefixIdx >= 0)
                {
                    int estEnd = Math.Min(prefixIdx + cleanedQuery.Length, pageText.Length);
                    return (prefixIdx, estEnd);
                }
            }
        }

        if (lo >= 0 && lo < pageText.Length)
        {
            return (lo, Math.Clamp(hi, lo + 1, pageText.Length));
        }

        return null;
    }

    private static string StripWhitespace(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if (!char.IsWhiteSpace(ch))
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static int SnapLeftToSentenceOrWord(string text, int leftBound, int selectionStart)
    {
        if (leftBound == 0)
        {
            return 0;
        }

        for (int i = leftBound; i < selectionStart; i++)
        {
            char ch = text[i];
            if ((ch == '.' || ch == '!' || ch == '?' || ch == '\n') && i + 1 < selectionStart)
            {
                if (char.IsWhiteSpace(text[i + 1]))
                {
                    int start = i + 1;
                    while (start < selectionStart && char.IsWhiteSpace(text[start])) start++;
                    if (start < selectionStart) return start;
                }
            }
        }

        int pos = leftBound;
        if (!char.IsWhiteSpace(text[pos]) && !char.IsWhiteSpace(text[pos - 1]))
        {
            while (pos < selectionStart && !char.IsWhiteSpace(text[pos])) pos++;
            while (pos < selectionStart && char.IsWhiteSpace(text[pos])) pos++;
        }

        return pos;
    }

    private static int SnapRightToSentenceOrWord(string text, int selectionEnd, int rightBound)
    {
        if (rightBound >= text.Length)
        {
            return text.Length;
        }

        for (int i = rightBound - 1; i >= selectionEnd; i--)
        {
            char ch = text[i];
            if (ch == '.' || ch == '!' || ch == '?')
            {
                return Math.Min(i + 1, text.Length);
            }
        }

        int pos = rightBound;
        if (!char.IsWhiteSpace(text[pos]) && pos > selectionEnd && !char.IsWhiteSpace(text[pos - 1]))
        {
            while (pos > selectionEnd && !char.IsWhiteSpace(text[pos - 1])) pos--;
        }

        while (pos > selectionEnd && char.IsWhiteSpace(text[pos - 1])) pos--;
        return pos;
    }

    /// <summary>
    /// Prompt for Word Selection mode:
    /// Contextual meaning + most common translations + 1-2 common example sentences.
    /// </summary>
    public static string BuildWordLookupPrompt(string word, string? context)
    {
        string cleanWord = CleanTappedWord(word);
        string? cleanContext = null;
        if (context is not null)
        {
            string c = CleanOcrText(context);
            if (!string.IsNullOrWhiteSpace(c) && !c.Equals(cleanWord, StringComparison.OrdinalIgnoreCase))
            {
                cleanContext = c;
            }
        }

        var sb = new StringBuilder();
        sb.Append("请帮我查询英文单词「");
        sb.Append(cleanWord);
        sb.Append("」。\n");
        if (cleanContext is not null)
        {
            sb.Append("\n上下文段落：\n\"");
            sb.Append(cleanContext);
            sb.Append("\"\n");
        }
        sb.Append("\n请简洁清晰地按以下几点回答：\n");
        sb.Append("1. 音标与词性\n");
        if (cleanContext is not null)
        {
            sb.Append("2. 在上述上下文中的准确中文含义（结合语境解释）\n");
            sb.Append("3. 该单词最常见的中文翻译/释义\n");
            sb.Append("4. 1～2 句常见英文例句及中文翻译");
        }
        else
        {
            sb.Append("2. 最常见的中文翻译/释义\n");
            sb.Append("3. 1～2 句常见英文例句及中文翻译");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Prompt for Text Box Selection mode:
    /// Translate the selected passage using its surrounding context.
    /// </summary>
    public static string BuildPassageTranslationPrompt(string selectedText, string? context)
    {
        string cleanSelection = CleanOcrText(selectedText);
        string? cleanContext = null;
        if (context is not null)
        {
            string c = CleanOcrText(context);
            if (!string.IsNullOrWhiteSpace(c) &&
                c.Length > cleanSelection.Length + 25 &&
                !c.Equals(cleanSelection, StringComparison.OrdinalIgnoreCase))
            {
                cleanContext = c;
            }
        }

        var sb = new StringBuilder();
        sb.Append("请结合上下文，将下面框选的英文内容翻译成自然流畅的中文，并对其中关键生词或难句结构做简要点拨：\n");
        sb.Append("\n【选中内容】\n\"");
        sb.Append(cleanSelection);
        sb.Append("\"\n");
        if (cleanContext is not null)
        {
            sb.Append("\n【所在上下文】\n\"");
            sb.Append(cleanContext);
            sb.Append('"');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Prompt for Box Selection "直译" action.
    /// </summary>
    public static string BuildLiteralTranslationPrompt(string selectedText)
    {
        string cleanSelection = CleanOcrText(selectedText);
        return $"直译成中文 不要修饰\n{cleanSelection}";
    }

    /// <summary>
    /// Prompt for Box Selection "为什么" action.
    /// </summary>
    public static string BuildWhyTranslationPrompt(string selectedText)
    {
        string cleanSelection = CleanOcrText(selectedText);
        return $"这里的({cleanSelection})是什么意思,为何这样翻译";
    }
}

