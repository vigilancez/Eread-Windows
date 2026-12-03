using System.Text;
using System.Text.RegularExpressions;
using EreadWindows.Core.Models;

namespace EreadWindows.Core.Ai;

/// <summary>
/// Builds structured prompts for AI assistants and extracts clean OCR context around a selection.
/// </summary>
public static class GeminiPromptBuilder
{
    public const string DefaultWordLookupTemplate =
        "请结合上下文解析英文单词「{word}」。\n" +
        "\n" +
        "上下文：\n" +
        "\"{context}\"\n" +
        "\n" +
        "请按以下精简格式直接回答（不要开场白和结束语，适合窄边栏快速扫读）：\n" +
        "\n" +
        "**{word}** /音标/ 词性（若为词形变化，附：原形 xxx）\n" +
        "1. **语境义**：在本句中的准确中文含义及简短解释（若与邻词构成固定搭配/短语动词，直接按整体短语解析）\n" +
        "2. **常见义**：2～3 个最高频中文释义（若语境义较特殊，用一句话点透核心意象/引申逻辑）\n" +
        "3. **常见搭配**：2～3 个高频地道搭配（附简短中文）\n" +
        "4. **例句**：1～2 句简短地道英文例句及中文翻译（难度贴近上述上下文）";

    private const string DefaultWordLookupNoContextTemplate =
        "请解析英文单词「{word}」。\n" +
        "\n" +
        "请按以下精简格式直接回答（不要开场白和结束语，适合窄边栏快速扫读）：\n" +
        "\n" +
        "**{word}** /音标/ 词性（若为词形变化，附：原形 xxx）\n" +
        "1. **常见义**：2～3 个最高频中文释义（若一词多义，用一句话点透核心意象）\n" +
        "2. **常见搭配**：2～3 个高频地道搭配（附简短中文）\n" +
        "3. **例句**：1～2 句简短地道英文例句及中文翻译";

    public const string DefaultPassageTranslationTemplate =
        "请结合上下文，将下面框选的英文内容翻译成自然流畅的中文，并对其中关键生词或难句结构做简要点拨：\n" +
        "\n" +
        "【选中内容】\n" +
        "\"{text}\"\n" +
        "\n" +
        "【所在上下文】\n" +
        "\"{context}\"";

    public const string DefaultLiteralTranslationTemplate =
        "直译成中文 不要修饰\n" +
        "{text}";

    public const string DefaultWhyTranslationTemplate =
        "这里的({text})是什么意思,为何这样翻译";

    public const string DefaultReadAloudTemplate =
        "请将下面的英文内容整理为可直接用于语音朗读的纯净英文文本：\n" +
        "- 严格保留原文，不要改写、翻译、总结或补充任何解释；\n" +
        "- 仅修复明显的 OCR 断词、异常空格或误混入正文中的孤立页码/脚注数字；\n" +
        "- 只输出最终的纯英文文本，严禁包含任何中文、开场白、结束语、外层引号或 Markdown 格式符号。\n" +
        "\n" +
        "{text}";

    private static readonly Regex HyphenLineBreakRegex = new(@"([A-Za-z])-\n([A-Za-z])", RegexOptions.Compiled);
    private static readonly Regex ParagraphBreakRegex = new(@"\n{2,}", RegexOptions.Compiled);
    private static readonly Regex MultiSpaceRegex = new(@"[ \t]{2,}", RegexOptions.Compiled);

    public static string GetDefaultTemplate(AiPromptKind kind) => kind switch
    {
        AiPromptKind.WordLookup => DefaultWordLookupTemplate,
        AiPromptKind.ContextTranslate => DefaultPassageTranslationTemplate,
        AiPromptKind.LiteralTranslate => DefaultLiteralTranslationTemplate,
        AiPromptKind.WhyTranslate => DefaultWhyTranslationTemplate,
        AiPromptKind.ReadAloud => DefaultReadAloudTemplate,
        _ => DefaultWordLookupTemplate
    };

    public static string? NormalizeTemplate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string normalized = raw
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Trim();

        return normalized.Length == 0 ? null : normalized;
    }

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
    /// Prompt for Word Selection mode ("AI 词解"):
    /// Contextual meaning first (including phrase/lemma detection), common meanings + core imagery,
    /// high-frequency collocations, and 1-2 level-appropriate example sentences.
    /// </summary>
    public static string BuildWordLookupPrompt(string word, string? context, string? customTemplate = null)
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

        string? normalizedCustom = NormalizeTemplate(customTemplate);
        if (normalizedCustom is not null &&
            !string.Equals(normalizedCustom, DefaultWordLookupTemplate, StringComparison.Ordinal))
        {
            return ApplyCustomTemplate(
                normalizedCustom,
                primaryValue: cleanWord,
                primaryLabel: "单词",
                contextValue: cleanContext,
                supportsContext: true);
        }

        if (cleanContext is not null)
        {
            return DefaultWordLookupTemplate
                .Replace("{word}", cleanWord, StringComparison.Ordinal)
                .Replace("{context}", cleanContext, StringComparison.Ordinal);
        }

        return DefaultWordLookupNoContextTemplate
            .Replace("{word}", cleanWord, StringComparison.Ordinal);
    }

    /// <summary>
    /// Prompt for Text Box Selection mode ("语境翻译"):
    /// Translate the selected passage using its surrounding context.
    /// </summary>
    public static string BuildPassageTranslationPrompt(string selectedText, string? context, string? customTemplate = null)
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

        string? normalizedCustom = NormalizeTemplate(customTemplate);
        if (normalizedCustom is not null &&
            !string.Equals(normalizedCustom, DefaultPassageTranslationTemplate, StringComparison.Ordinal))
        {
            return ApplyCustomTemplate(
                normalizedCustom,
                primaryValue: cleanSelection,
                primaryLabel: "选中内容",
                contextValue: cleanContext,
                supportsContext: true);
        }

        var sb = new StringBuilder();
        sb.Append("请结合上下文，将下面框选的英文内容翻译成自然流畅的中文，并对其中关键生词或难句结构做简要点拨：\n");
        sb.Append("\n【选中内容】\n\"");
        sb.Append(cleanSelection);
        sb.Append('"');
        if (cleanContext is not null)
        {
            sb.Append("\n\n【所在上下文】\n\"");
            sb.Append(cleanContext);
            sb.Append('"');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Prompt for Box Selection "直译" action.
    /// </summary>
    public static string BuildLiteralTranslationPrompt(string selectedText, string? customTemplate = null)
    {
        string cleanSelection = CleanOcrText(selectedText);
        string? normalizedCustom = NormalizeTemplate(customTemplate);
        if (normalizedCustom is not null &&
            !string.Equals(normalizedCustom, DefaultLiteralTranslationTemplate, StringComparison.Ordinal))
        {
            return ApplyCustomTemplate(
                normalizedCustom,
                primaryValue: cleanSelection,
                primaryLabel: null,
                contextValue: null,
                supportsContext: false);
        }

        return $"直译成中文 不要修饰\n{cleanSelection}";
    }

    /// <summary>
    /// Prompt for Box Selection "为什么" action.
    /// </summary>
    public static string BuildWhyTranslationPrompt(string selectedText, string? customTemplate = null)
    {
        string cleanSelection = CleanOcrText(selectedText);
        string? normalizedCustom = NormalizeTemplate(customTemplate);
        if (normalizedCustom is not null &&
            !string.Equals(normalizedCustom, DefaultWhyTranslationTemplate, StringComparison.Ordinal))
        {
            return ApplyCustomTemplate(
                normalizedCustom,
                primaryValue: cleanSelection,
                primaryLabel: null,
                contextValue: null,
                supportsContext: false);
        }

        return $"这里的({cleanSelection})是什么意思,为何这样翻译";
    }

    /// <summary>
    /// Prompt for "朗读" action:
    /// Outputs clean English-only text ready for the web AI's built-in read-aloud button.
    /// </summary>
    public static string BuildReadAloudPrompt(string selectedText, string? customTemplate = null)
    {
        string cleanSelection = CleanOcrText(selectedText);
        string? normalizedCustom = NormalizeTemplate(customTemplate);
        if (normalizedCustom is not null &&
            !string.Equals(normalizedCustom, DefaultReadAloudTemplate, StringComparison.Ordinal))
        {
            return ApplyCustomTemplate(
                normalizedCustom,
                primaryValue: cleanSelection,
                primaryLabel: null,
                contextValue: null,
                supportsContext: false);
        }

        return DefaultReadAloudTemplate.Replace("{text}", cleanSelection, StringComparison.Ordinal);
    }

    private static string ApplyCustomTemplate(
        string template,
        string primaryValue,
        string? primaryLabel,
        string? contextValue,
        bool supportsContext)
    {
        bool hasPrimaryPlaceholder =
            template.Contains("{word}", StringComparison.OrdinalIgnoreCase) ||
            template.Contains("{text}", StringComparison.OrdinalIgnoreCase);
        bool hasContextPlaceholder =
            template.Contains("{context}", StringComparison.OrdinalIgnoreCase);

        string result = template
            .Replace("{word}", primaryValue, StringComparison.OrdinalIgnoreCase)
            .Replace("{text}", primaryValue, StringComparison.OrdinalIgnoreCase);

        if (hasContextPlaceholder)
        {
            result = result.Replace(
                "{context}",
                string.IsNullOrWhiteSpace(contextValue) ? "（无）" : contextValue,
                StringComparison.OrdinalIgnoreCase);
        }

        if (!hasPrimaryPlaceholder && !string.IsNullOrWhiteSpace(primaryValue))
        {
            var sb = new StringBuilder(result);
            sb.Append('\n');
            if (!string.IsNullOrWhiteSpace(primaryLabel))
            {
                sb.Append('\n');
                sb.Append(primaryLabel);
                sb.Append('：');
            }
            sb.Append(primaryValue);

            if (supportsContext && !hasContextPlaceholder && !string.IsNullOrWhiteSpace(contextValue))
            {
                sb.Append("\n上下文：");
                sb.Append(contextValue);
            }

            result = sb.ToString();
        }

        return result;
    }
}

