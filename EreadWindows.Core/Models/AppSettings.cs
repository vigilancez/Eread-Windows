using EreadWindows.Core.Documents;

namespace EreadWindows.Core.Models;

public enum WordLookupGesture
{
    SingleClickSelectDoubleClickLookup = 0,
    SingleClickSelectClickAgainLookup = 1
}

public enum WorkspacePaneKind
{
    Pdf = 0,
    Dictionary = 1,
    Gemini = 2
}

public enum WebSearchEngineKind
{
    Bing = 0,
    Google = 1
}

public sealed class AppSettings
{
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 860;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool IsMaximized { get; set; }

    public double? HistoryWindowLeft { get; set; }
    public double? HistoryWindowTop { get; set; }
    public double? HistoryWindowWidth { get; set; }
    public double? HistoryWindowHeight { get; set; }

    /// <summary>Left PDF pane fraction of the total window width in two-pane mode (0.25 .. 0.80).</summary>
    public double SplitRatio { get; set; } = 0.56;

    /// <summary>0 = Dictionary tab, 1 = Gemini AI tab (used in two-pane tabbed mode).</summary>
    public int ActiveRightTab { get; set; } = 0;

    /// <summary>When true, PDF, Offline Dictionary, and Gemini AI are all shown simultaneously as 3 independent panes.</summary>
    public bool IsThreePaneMode { get; set; } = false;

    /// <summary>When true in two-pane mode, PDF is placed on the right and Dictionary/Gemini on the left.</summary>
    public bool IsPdfOnRightInTwoPane { get; set; } = false;

    /// <summary>Left-to-right display order of the 3 panes in independent three-pane mode.</summary>
    public List<WorkspacePaneKind> PaneOrder { get; set; } = new()
    {
        WorkspacePaneKind.Pdf,
        WorkspacePaneKind.Dictionary,
        WorkspacePaneKind.Gemini
    };

    /// <summary>Relative width weights (summing to 1.0) for each pane in three-pane mode; weights follow panes when reordered.</summary>
    public double ThreePanePdfWeight { get; set; } = 0.44;
    public double ThreePaneDictWeight { get; set; } = 0.28;
    public double ThreePaneGeminiWeight { get; set; } = 0.28;

    public string? LastPdfPath { get; set; }
    public int LastPdfPageIndex { get; set; }
    public double PdfZoomFactor { get; set; } = 1.0;

    /// <summary>Last opened reading document path (PDF, EPUB, TXT, or Markdown). Falls back to LastPdfPath.</summary>
    public string? LastDocumentPath { get; set; }

    /// <summary>Saved chapter index for the last opened EPUB / reflowable document.</summary>
    public int LastReflowableChapterIndex { get; set; }

    /// <summary>Saved vertical scroll ratio (0..1) inside the active reflowable chapter.</summary>
    public double LastReflowableScrollRatio { get; set; }

    /// <summary>Font zoom percent (60..220) for EPUB / TXT / Markdown / clipboard reading.</summary>
    public int ReflowableZoomPercent { get; set; } = 100;

    /// <summary>Preferred search engine for the embedded web reader address bar (Bing or Google).</summary>
    public WebSearchEngineKind WebSearchEngine { get; set; } = WebSearchEngineKind.Bing;

    /// <summary>Whether the embedded web reader address bar is visible on Web tabs.</summary>
    public bool ShowWebAddressBar { get; set; } = true;

    /// <summary>Ordered open reading tabs persisted across restarts (local files + unclosed clipboard tabs).</summary>
    public List<PersistedReaderTab> OpenTabs { get; set; } = new();

    /// <summary>TabId of the currently active reading tab.</summary>
    public string? ActiveTabId { get; set; }

    /// <summary>Local folders scanned recursively for .mdx / .mdd / .css / .js / .ini files (zero-copy).</summary>
    public List<string> DictionaryFolders { get; set; } = new();

    /// <summary>Dictionary IDs disabled by the user.</summary>
    public HashSet<string> DisabledDictionaryIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>User-preferred display and lookup priority order of offline dictionary IDs (top = highest priority).</summary>
    public List<string> DictionaryOrder { get; set; } = new();

    /// <summary>Independent zoom percent (50..150) for the offline dictionary WebView2.</summary>
    public int DictionaryZoomPercent { get; set; } = 100;

    /// <summary>Independent zoom percent (50..150) for the Gemini AI WebView2.</summary>
    public int GeminiZoomPercent { get; set; } = 100;

    public bool AutoPronounceEnabled { get; set; } = true;
    public WordLookupGesture WordLookupGesture { get; set; } = WordLookupGesture.SingleClickSelectDoubleClickLookup;
    public AiProviderKind SelectedAiProvider { get; set; } = AiProviderCatalog.DefaultProvider;
    public bool GeminiCompactModeEnabled { get; set; } = true;

    /// <summary>Enables global dark mode across the app UI, dictionary, and Gemini pane.</summary>
    public bool IsDarkModeEnabled { get; set; } = false;

    /// <summary>Independent toggle for eye-friendly hue-preserving dark paper inversion on PDF pages (off by default).</summary>
    public bool PdfDarkReadingEnabled { get; set; } = false;

    /// <summary>Whether selecting text in the PDF automatically pops up the floating secondary action menu.</summary>
    public bool AutoShowPdfSelectionMenu { get; set; } = true;

    /// <summary>Normalized horizontal position (0..1) of the floating control hub button.</summary>
    public double FloatingButtonRelX { get; set; } = 1.0;

    /// <summary>Normalized vertical position (0..1) of the floating control hub button.</summary>
    public double FloatingButtonRelY { get; set; } = 0.0;

    /// <summary>User-configurable shortcuts for the PDF selection secondary menu actions.</summary>
    public PdfActionShortcutSettings PdfActionShortcuts { get; set; } = new();

    /// <summary>Optional user-customized prompt templates for the PDF selection AI actions.</summary>
    public AiPromptSettings AiPrompts { get; set; } = new();
}

