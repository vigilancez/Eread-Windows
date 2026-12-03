using EreadWindows.Core.Ai;
using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public class GeminiPromptBuilderTests
{
    [Fact]
    public void CleanOcrText_RejoinsHyphenatedWordsAndPreservesParagraphs()
    {
        string raw = "Modern distrib-\nuted systems rely on\nconsensus algorithms.\n\nSecond para-\ngraph starts here.";
        string cleaned = GeminiPromptBuilder.CleanOcrText(raw);
        Assert.Equal(
            "Modern distributed systems rely on consensus algorithms.\n\nSecond paragraph starts here.",
            cleaned);
    }

    [Fact]
    public void CleanTappedWord_StripsPunctuationButPreservesHyphensAndApostrophes()
    {
        Assert.Equal("ephemeral", GeminiPromptBuilder.CleanTappedWord("\"ephemeral,\""));
        Assert.Equal("state-of-the-art", GeminiPromptBuilder.CleanTappedWord("(state-of-the-art)."));
        Assert.Equal("don't", GeminiPromptBuilder.CleanTappedWord("don't!"));
    }

    [Fact]
    public void ExtractSurroundingContext_ReturnsEnclosingParagraphAroundWord()
    {
        string pageText = """
            First unrelated paragraph about hardware.

            The ephemeral nature of cloud containers requires careful state management. Engineers design stateless services whenever possible.

            Third paragraph about networking.
            """.Replace("\r\n", "\n");

        string word = "ephemeral";
        int start = pageText.IndexOf(word, StringComparison.Ordinal);
        int end = start + word.Length;

        string ctx = GeminiPromptBuilder.ExtractSurroundingContext(
            pageText: pageText,
            startIndex: start,
            endIndex: end,
            fallbackSelectedText: word);

        Assert.Contains("The ephemeral nature of cloud containers", ctx);
        Assert.Contains("Engineers design stateless services", ctx);
        Assert.DoesNotContain("First unrelated paragraph", ctx);
        Assert.DoesNotContain("Third paragraph", ctx);
    }

    [Fact]
    public void BuildWordLookupPrompt_PrioritizesContextMeaningAndIncludesNewDimensions()
    {
        string prompt = GeminiPromptBuilder.BuildWordLookupPrompt(
            word: "mitigate,",
            context: "These techniques help mitigate latency spikes in production.");

        Assert.Contains("mitigate", prompt);
        Assert.Contains("These techniques help mitigate latency spikes in production.", prompt);
        Assert.Contains("语境义", prompt);
        Assert.Contains("常见义", prompt);
        Assert.Contains("常见搭配", prompt);
        Assert.Contains("例句", prompt);
        Assert.Contains("固定搭配", prompt);
        Assert.Contains("原形", prompt);
        Assert.True(
            prompt.IndexOf("语境义", StringComparison.Ordinal) < prompt.IndexOf("常见义", StringComparison.Ordinal),
            "Context meaning should appear before general meanings.");
    }

    [Fact]
    public void BuildWordLookupPrompt_WithoutContext_OmitsContextSection()
    {
        string prompt = GeminiPromptBuilder.BuildWordLookupPrompt(word: "sought", context: null);

        Assert.Contains("sought", prompt);
        Assert.DoesNotContain("语境义", prompt);
        Assert.Contains("常见义", prompt);
        Assert.Contains("常见搭配", prompt);
        Assert.Contains("例句", prompt);
    }

    [Fact]
    public void BuildWordLookupPrompt_UsesCustomTemplatePlaceholdersAndFallback()
    {
        string custom = "词：{word}\n句：{context}\n只给中文解释";
        string rendered = GeminiPromptBuilder.BuildWordLookupPrompt(
            word: "ephemeral",
            context: "Trends are ephemeral.",
            customTemplate: custom);

        Assert.Equal("词：ephemeral\n句：Trends are ephemeral.\n只给中文解释", rendered);

        string noPlaceholder = GeminiPromptBuilder.BuildWordLookupPrompt(
            word: "ephemeral",
            context: "Trends are ephemeral.",
            customTemplate: "用小学生能听懂的话解释");

        Assert.Contains("用小学生能听懂的话解释", noPlaceholder);
        Assert.Contains("单词：ephemeral", noPlaceholder);
        Assert.Contains("上下文：Trends are ephemeral.", noPlaceholder);
    }

    [Fact]
    public void CustomTemplates_WorkForPassageLiteralAndWhyActions()
    {
        string passage = GeminiPromptBuilder.BuildPassageTranslationPrompt(
            "take it for granted",
            "We often take it for granted in daily life and forget to appreciate it.",
            "翻译：{text}\n语境：{context}");
        Assert.Contains("翻译：take it for granted", passage);
        Assert.Contains("语境：We often take it for granted", passage);

        string literal = GeminiPromptBuilder.BuildLiteralTranslationPrompt(
            "break a leg",
            "逐字直译：{text}");
        Assert.Equal("逐字直译：break a leg", literal);

        string why = GeminiPromptBuilder.BuildWhyTranslationPrompt(
            "once in a blue moon",
            "解释一下为什么这样翻");
        Assert.Equal("解释一下为什么这样翻\nonce in a blue moon", why);

        string readAloudDefault = GeminiPromptBuilder.BuildReadAloudPrompt("Modern distrib-\nuted systems.");
        Assert.Contains("纯净英文文本", readAloudDefault);
        Assert.Contains("严禁包含任何中文、开场白", readAloudDefault);
        Assert.Contains("Modern distributed systems.", readAloudDefault);

        string readAloudCustom = GeminiPromptBuilder.BuildReadAloudPrompt(
            "Hello world.",
            "Read cleanly:\n{text}");
        Assert.Equal("Read cleanly:\nHello world.", readAloudCustom);
    }

    [Fact]
    public void AiPromptSettings_NormalizesDefaultAndBlankBackToNull()
    {
        var settings = new AiPromptSettings();
        Assert.False(settings.IsCustomized(AiPromptKind.WordLookup));
        Assert.Equal(GeminiPromptBuilder.DefaultWordLookupTemplate, settings.GetEffectiveTemplate(AiPromptKind.WordLookup));

        settings.SetCustomTemplate(AiPromptKind.WordLookup, "自定义：{word}");
        Assert.True(settings.IsCustomized(AiPromptKind.WordLookup));
        Assert.Equal("自定义：{word}", settings.GetEffectiveTemplate(AiPromptKind.WordLookup));

        // Setting back to default (with Windows CRLF) normalizes to null
        settings.SetCustomTemplate(
            AiPromptKind.WordLookup,
            GeminiPromptBuilder.DefaultWordLookupTemplate.Replace("\n", "\r\n"));
        Assert.False(settings.IsCustomized(AiPromptKind.WordLookup));
        Assert.Null(settings.WordLookupTemplate);
    }

    [Fact]
    public void BuildPassageTranslationPrompt_IncludesSelectionAndDistinctContext()
    {
        string selection = "consensus algorithms tolerate partial failures";
        string context = "In distributed databases, consensus algorithms tolerate partial failures while maintaining linearizability across replicas.";
        string prompt = GeminiPromptBuilder.BuildPassageTranslationPrompt(selection, context);

        Assert.Contains("【选中内容】", prompt);
        Assert.Contains(selection, prompt);
        Assert.Contains("【所在上下文】", prompt);
        Assert.Contains(context, prompt);
    }

    [Fact]
    public void BuildPassageTranslationPrompt_OmitsRedundantContextWhenIdentical()
    {
        string selection = "Hello world from OCR.";
        string prompt = GeminiPromptBuilder.BuildPassageTranslationPrompt(selection, selection);

        Assert.Contains("【选中内容】", prompt);
        Assert.DoesNotContain("【所在上下文】", prompt);
    }

    [Fact]
    public void BuildLiteralTranslationPrompt_PrependsInstructionBeforeCleanedText()
    {
        string prompt = GeminiPromptBuilder.BuildLiteralTranslationPrompt("Modern distrib-\nuted systems");
        Assert.Equal("直译成中文 不要修饰\nModern distributed systems", prompt);
    }

    [Fact]
    public void BuildWhyTranslationPrompt_WrapsCleanedTextInParentheses()
    {
        string prompt = GeminiPromptBuilder.BuildWhyTranslationPrompt("take it for granted");
        Assert.Equal("这里的(take it for granted)是什么意思,为何这样翻译", prompt);
    }
}

