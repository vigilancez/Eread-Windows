using EreadWindows.Core.Ai;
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
    public void BuildWordLookupPrompt_IncludesWordContextCommonMeaningsAndExamples()
    {
        string prompt = GeminiPromptBuilder.BuildWordLookupPrompt(
            word: "mitigate,",
            context: "These techniques help mitigate latency spikes in production.");

        Assert.Contains("mitigate", prompt);
        Assert.Contains("These techniques help mitigate latency spikes in production.", prompt);
        Assert.Contains("上下文", prompt);
        Assert.Contains("最常见的中文翻译", prompt);
        Assert.Contains("例句", prompt);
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

