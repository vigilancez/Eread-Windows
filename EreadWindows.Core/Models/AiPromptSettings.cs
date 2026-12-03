using EreadWindows.Core.Ai;

namespace EreadWindows.Core.Models;

/// <summary>
/// Built-in AI prompt actions available in the PDF floating selection menu.
/// </summary>
public enum AiPromptKind
{
    WordLookup = 0,
    ContextTranslate = 1,
    LiteralTranslate = 2,
    WhyTranslate = 3,
    ReadAloud = 4
}

/// <summary>
/// Stores optional user-customized prompt templates for the AI actions.
/// A null or empty value means "use the built-in default template".
/// </summary>
public sealed class AiPromptSettings
{
    public static readonly IReadOnlyList<AiPromptKind> OrderedKinds =
    [
        AiPromptKind.WordLookup,
        AiPromptKind.ContextTranslate,
        AiPromptKind.LiteralTranslate,
        AiPromptKind.WhyTranslate,
        AiPromptKind.ReadAloud
    ];

    public string? WordLookupTemplate { get; set; }
    public string? ContextTranslateTemplate { get; set; }
    public string? LiteralTranslateTemplate { get; set; }
    public string? WhyTranslateTemplate { get; set; }
    public string? ReadAloudTemplate { get; set; }

    public string? GetCustomTemplate(AiPromptKind kind) => kind switch
    {
        AiPromptKind.WordLookup => WordLookupTemplate,
        AiPromptKind.ContextTranslate => ContextTranslateTemplate,
        AiPromptKind.LiteralTranslate => LiteralTranslateTemplate,
        AiPromptKind.WhyTranslate => WhyTranslateTemplate,
        AiPromptKind.ReadAloud => ReadAloudTemplate,
        _ => null
    };

    public void SetCustomTemplate(AiPromptKind kind, string? template)
    {
        string? normalized = NormalizeOrNullIfDefault(kind, template);
        switch (kind)
        {
            case AiPromptKind.WordLookup:
                WordLookupTemplate = normalized;
                break;
            case AiPromptKind.ContextTranslate:
                ContextTranslateTemplate = normalized;
                break;
            case AiPromptKind.LiteralTranslate:
                LiteralTranslateTemplate = normalized;
                break;
            case AiPromptKind.WhyTranslate:
                WhyTranslateTemplate = normalized;
                break;
            case AiPromptKind.ReadAloud:
                ReadAloudTemplate = normalized;
                break;
        }
    }

    public string GetEffectiveTemplate(AiPromptKind kind) =>
        GetCustomTemplate(kind) ?? GeminiPromptBuilder.GetDefaultTemplate(kind);

    public bool IsCustomized(AiPromptKind kind) =>
        !string.IsNullOrWhiteSpace(GetCustomTemplate(kind));

    public void ResetToDefault(AiPromptKind kind) => SetCustomTemplate(kind, null);

    public void ResetAllToDefaults()
    {
        WordLookupTemplate = null;
        ContextTranslateTemplate = null;
        LiteralTranslateTemplate = null;
        WhyTranslateTemplate = null;
        ReadAloudTemplate = null;
    }

    public void Normalize()
    {
        WordLookupTemplate = NormalizeOrNullIfDefault(AiPromptKind.WordLookup, WordLookupTemplate);
        ContextTranslateTemplate = NormalizeOrNullIfDefault(AiPromptKind.ContextTranslate, ContextTranslateTemplate);
        LiteralTranslateTemplate = NormalizeOrNullIfDefault(AiPromptKind.LiteralTranslate, LiteralTranslateTemplate);
        WhyTranslateTemplate = NormalizeOrNullIfDefault(AiPromptKind.WhyTranslate, WhyTranslateTemplate);
        ReadAloudTemplate = NormalizeOrNullIfDefault(AiPromptKind.ReadAloud, ReadAloudTemplate);
    }

    public AiPromptSettings Clone() => new()
    {
        WordLookupTemplate = WordLookupTemplate,
        ContextTranslateTemplate = ContextTranslateTemplate,
        LiteralTranslateTemplate = LiteralTranslateTemplate,
        WhyTranslateTemplate = WhyTranslateTemplate,
        ReadAloudTemplate = ReadAloudTemplate
    };

    public static string GetLabel(AiPromptKind kind) => kind switch
    {
        AiPromptKind.WordLookup => "AI 词解（选中单词）",
        AiPromptKind.ContextTranslate => "语境翻译（结合上下文翻译）",
        AiPromptKind.LiteralTranslate => "直译（逐字直译）",
        AiPromptKind.WhyTranslate => "为什么（追问翻译原因）",
        AiPromptKind.ReadAloud => "朗读（生成纯净英文朗读稿）",
        _ => "AI 提示词"
    };

    public static string GetPlaceholderHint(AiPromptKind kind) => kind switch
    {
        AiPromptKind.WordLookup => "可用占位符：{word}（单词）、{context}（上下文段落）",
        AiPromptKind.ContextTranslate => "可用占位符：{text}（选中内容）、{context}（上下文段落）",
        AiPromptKind.LiteralTranslate => "可用占位符：{text}（选中内容）",
        AiPromptKind.WhyTranslate => "可用占位符：{text}（选中内容）",
        AiPromptKind.ReadAloud => "可用占位符：{text}（选中内容）",
        _ => string.Empty
    };

    private static string? NormalizeOrNullIfDefault(AiPromptKind kind, string? template)
    {
        string? normalized = GeminiPromptBuilder.NormalizeTemplate(template);
        if (normalized is null)
        {
            return null;
        }

        string defaultTemplate = GeminiPromptBuilder.NormalizeTemplate(GeminiPromptBuilder.GetDefaultTemplate(kind))!;
        return string.Equals(normalized, defaultTemplate, StringComparison.Ordinal)
            ? null
            : normalized;
    }
}

