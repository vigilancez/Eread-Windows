using System.Numerics;
using System.Runtime.InteropServices;
using EreadWindows.Core.Ai;
using EreadWindows.Core.Dict;
using EreadWindows.Core.Documents;
using EreadWindows.Core.Models;
using EreadWindows.Services;
using EreadWindows.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace EreadWindows.Views;

public sealed partial class MainWindow : Window
{
    private const double DefaultSplitRatio = 0.56;
    private const double MinTwoPaneWidth = 280;
    private const double MinThreePaneWidth = 200;
    private const double SplitterThickness = 6;
    private const double FabSize = 24;
    private const double FabMarginX = 8;
    private const double FabMarginY = 12;
    private const double DragThresholdPx = 5.0;
    private const double PaneDragThresholdPx = 6.0;

    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Win32Point lpPoint);

    private enum PendingHubFocus
    {
        None,
        PageJump
    }

    private readonly SettingsService _settingsService;
    private readonly LocalDictServer _localDictServer;
    private readonly DictionaryRepository _dictionaryRepository;
    private readonly LookupHistoryStore _lookupHistoryStore;
    private readonly AppWindow _appWindow;
    private readonly ReaderTabManager _tabManager = new();
    private readonly ClipboardTabStorage _clipboardTabStorage;
    private readonly SemaphoreSlim _tabOperationLock = new(1, 1);
    private string? _loadedReflowableTabId;
    private string? _loadedWebTabId;
    private bool _isWebReaderModeActive;
    private WebSearchEngineKind _webSearchEngine = WebSearchEngineKind.Bing;
    private bool _isSwitchingTab;
    private LookupHistoryWindow? _historyWindow;

    // Workspace layout state (2-pane tabbed vs 3-pane independent + drag order)
    private bool _isThreePaneMode;
    private bool _isPdfOnRightInTwoPane;
    private double _splitRatio = DefaultSplitRatio;
    private List<WorkspacePaneKind> _paneOrder = new(WorkspaceLayoutHelper.DefaultPaneOrder);
    private double _threePanePdfWeight = WorkspaceLayoutHelper.DefaultThreePanePdfWeight;
    private double _threePaneDictWeight = WorkspaceLayoutHelper.DefaultThreePaneDictWeight;
    private double _threePaneGeminiWeight = WorkspaceLayoutHelper.DefaultThreePaneGeminiWeight;

    // Dual-splitter drag state
    private int _draggingSplitterIndex = -1;
    private Border? _activeSplitterBar;
    private Border? _activeSplitterGrip;
    private double _dragStartWindowX;
    private double _dragStartSlot0Width;
    private double _dragStartSlot1Width;
    private double _dragStartSlot2Width;
    private double _pendingSplitRatio;
    private double _pendingSlot0Weight;
    private double _pendingSlot1Weight;
    private double _pendingSlot2Weight;

    // Pane header drag-to-reorder state
    private bool _paneDragPointerDown;
    private bool _isDraggingPane;
    private WorkspacePaneKind _draggingPane;
    private Grid? _draggingHeader;
    private Point _paneDragStartPt;
    private int _dragSourceSlot;
    private int _dragTargetSlot;
    private (double Left, double Width)[] _dragSlotRects = Array.Empty<(double, double)>();

    private bool _windowDragPending;
    private Point _windowDragStartPt;

    private bool _fabPointerDown;
    private bool _fabDragged;
    private bool _fabHovered;
    private bool _hubIsOpen;
    private Point _fabDragStartPointer;
    private double _fabDragStartLeft;
    private double _fabDragStartTop;
    private double _fabRelX = 1.0;
    private double _fabRelY = 0.0;
    private PendingHubFocus _pendingHubFocus = PendingHubFocus.None;

    private bool _isInitialized;
    private bool _isFullScreen;
    private bool _isDarkMode;
    private bool _pdfDarkReadingEnabled;
    private bool _isModalDialogOpen;
    private PdfActionShortcutSettings _pdfShortcuts = new();

    public MainViewModel ViewModel { get; } = new();
    public IntPtr WindowHandle { get; }

    public MainWindow(
        SettingsService settingsService,
        LocalDictServer localDictServer,
        DictionaryRepository dictionaryRepository,
        LookupHistoryStore lookupHistoryStore)
    {
        _settingsService = settingsService;
        _localDictServer = localDictServer;
        _dictionaryRepository = dictionaryRepository;
        _lookupHistoryStore = lookupHistoryStore;
        _clipboardTabStorage = new ClipboardTabStorage(_settingsService.SettingsDirectory);

        InitializeComponent();

        WindowHandle = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(WindowHandle);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        ConfigureWindowChrome();
        ApplyInitialSettings();
        WirePaneEvents();
        UpdateServerStatusBanner();

        _appWindow.Changed += AppWindow_Changed;
        Closed += MainWindow_Closed;
        _isInitialized = true;

        InitializeRuntimeContentAsync();
    }

    private void ConfigureWindowChrome()
    {
        if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }

        ApplyBorderlessChrome();

        string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icoPath))
        {
            _appWindow.SetIcon(icoPath);
        }

        string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png");
        if (File.Exists(pngPath))
        {
            HubAppIcon.Source = new BitmapImage(new Uri(pngPath));
        }

        ThemeHelper.ApplyWindowChromeTheme(WindowHandle, _appWindow.TitleBar, _settingsService.Current.IsDarkModeEnabled);

        // Elevate floating settings button & pane drag ghost card with crisp Fluent shadows
        FloatingFab.Translation = new Vector3(0, 0, 28);
        DragGhostCard.Translation = new Vector3(0, 0, 24);

        // Set horizontal resize cursor on both splitters
        var resizeCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        SetProtectedCursor(SplitterBar1, resizeCursor);
        SetProtectedCursor(SplitterBar2, resizeCursor);

        // Set hand cursor on floating FAB and draggable pane headers
        var handCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        SetProtectedCursor(FloatingFab, handCursor);
        SetProtectedCursor(PdfPaneHeader, handCursor);
        SetProtectedCursor(DictPaneHeader, handCursor);
        SetProtectedCursor(GeminiPaneHeader, handCursor);
    }

    private static void SetProtectedCursor(UIElement element, InputCursor cursor)
    {
        element.GetType()
            .GetProperty("ProtectedCursor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(element, cursor);
    }

    private static RectInt32 ResolveSafeWindowBounds(
        int desiredWidth,
        int desiredHeight,
        int? savedLeft,
        int? savedTop)
    {
        try
        {
            var displays = DisplayArea.FindAll();
            DisplayArea? primary = DisplayArea.Primary;

            if (savedLeft.HasValue && savedTop.HasValue && displays is not null)
            {
                int rawX = savedLeft.Value;
                int rawY = savedTop.Value;
                int rawRight = rawX + desiredWidth;
                int rawBottom = rawY + desiredHeight;

                DisplayArea? bestDisplay = null;
                long bestOverlapArea = 0;

                for (int i = 0; i < displays.Count; i++)
                {
                    var d = displays[i];
                    var wa = d.WorkArea;
                    int interLeft = Math.Max(rawX, wa.X);
                    int interTop = Math.Max(rawY, wa.Y);
                    int interRight = Math.Min(rawRight, wa.X + wa.Width);
                    int interBottom = Math.Min(rawBottom, wa.Y + wa.Height);
                    int interW = interRight - interLeft;
                    int interH = interBottom - interTop;

                    if (interW >= 120 && interH >= 80)
                    {
                        long area = (long)interW * interH;
                        if (area > bestOverlapArea)
                        {
                            bestOverlapArea = area;
                            bestDisplay = d;
                        }
                    }
                }

                if (bestDisplay is not null)
                {
                    var wa = bestDisplay.WorkArea;
                    int clampedW = Math.Clamp(desiredWidth, Math.Min(720, wa.Width), wa.Width);
                    int clampedH = Math.Clamp(desiredHeight, Math.Min(500, wa.Height), wa.Height);
                    int clampedX = Math.Clamp(rawX, wa.X - clampedW + 160, wa.X + wa.Width - 160);
                    int clampedY = Math.Clamp(rawY, wa.Y, Math.Max(wa.Y, wa.Y + wa.Height - 100));
                    return new RectInt32(clampedX, clampedY, clampedW, clampedH);
                }
            }

            if (primary is not null)
            {
                var wa = primary.WorkArea;
                int clampedW = Math.Clamp(desiredWidth, Math.Min(720, wa.Width), wa.Width);
                int clampedH = Math.Clamp(desiredHeight, Math.Min(500, wa.Height), wa.Height);
                int centeredX = wa.X + (wa.Width - clampedW) / 2;
                int centeredY = wa.Y + (wa.Height - clampedH) / 2;
                return new RectInt32(centeredX, centeredY, clampedW, clampedH);
            }
        }
        catch
        {
        }

        return new RectInt32(savedLeft ?? 80, savedTop ?? 60, Math.Max(720, desiredWidth), Math.Max(500, desiredHeight));
    }

    private void ApplyBorderlessChrome()
    {
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }
    }

    private void ApplyInitialSettings()
    {
        var s = _settingsService.Current;
        ViewModel.LoadFromSettings(s);
        _fabRelX = Math.Clamp(s.FloatingButtonRelX, 0.0, 1.0);
        _fabRelY = Math.Clamp(s.FloatingButtonRelY, 0.0, 1.0);

        // Restore window size and position safely within currently connected monitor work areas
        int width = (int)Math.Round(s.WindowWidth);
        int height = (int)Math.Round(s.WindowHeight);
        int? savedLeft = s.WindowLeft.HasValue ? (int)Math.Round(s.WindowLeft.Value) : null;
        int? savedTop = s.WindowTop.HasValue ? (int)Math.Round(s.WindowTop.Value) : null;
        var safeRect = ResolveSafeWindowBounds(width, height, savedLeft, savedTop);
        _appWindow.MoveAndResize(safeRect);

        if (s.IsMaximized && _appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }

        _splitRatio = Math.Clamp(s.SplitRatio, 0.25, 0.80);
        _isThreePaneMode = s.IsThreePaneMode;
        _isPdfOnRightInTwoPane = s.IsPdfOnRightInTwoPane;
        _paneOrder = WorkspaceLayoutHelper.NormalizePaneOrder(s.PaneOrder);
        var (pdfW, dictW, geminiW) = WorkspaceLayoutHelper.NormalizeThreePaneWeights(
            s.ThreePanePdfWeight,
            s.ThreePaneDictWeight,
            s.ThreePaneGeminiWeight);
        _threePanePdfWeight = pdfW;
        _threePaneDictWeight = dictW;
        _threePaneGeminiWeight = geminiW;

        ApplyWorkspaceLayout(persist: false, immediatePdfResize: false);
        ApplyTheme(s.IsDarkModeEnabled, s.PdfDarkReadingEnabled, persist: false);
        SyncFloatingHubState();
    }

    private void WirePaneEvents()
    {
        var s = _settingsService.Current;

        // 1. Left Reading Pane (PDF + Reflowable EPUB/TXT/Markdown/Clipboard + Embedded Web)
        _webSearchEngine = s.WebSearchEngine;
        PdfReader.LookupGesture = s.WordLookupGesture;
        PdfReader.SetAutoShowSelectionMenu(s.AutoShowPdfSelectionMenu);
        ReflowableReader.AttachServer(_localDictServer, s.ReflowableZoomPercent);
        ReflowableReader.LookupGesture = s.WordLookupGesture;
        ReflowableReader.SetAutoShowSelectionMenu(s.AutoShowPdfSelectionMenu);
        ReflowableReader.SetDarkMode(_isDarkMode);
        WebReader.AttachServer(_localDictServer, _webSearchEngine);
        WebReader.SetAutoShowSelectionMenu(s.AutoShowPdfSelectionMenu);
        WebReader.SetDarkMode(_isDarkMode);
        UpdatePdfSelectionMenuToggleButton();
        UpdateWebToolbarState();

        PdfReader.OpenFileRequested += async () => await OpenPdfWithPickerAsync();
        PdfReader.OpenClipboardRequested += async () => await OpenClipboardReadingAsync();
        PdfReader.OpenWebRequested += async () => await FocusOrOpenWebTabAsync();
        PdfReader.FileDropped += async path => await OpenDocumentAsync(path);
        PdfReader.DocumentOpened += result =>
        {
            ViewModel.DocumentTitle = result.Title;
            ViewModel.PageCount = result.PageCount;
            if (_tabManager.ActiveTab is { IsPdf: true } activePdf &&
                string.Equals(activePdf.FilePath, result.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                _tabManager.UpdateTabTitle(activePdf.TabId, result.Title);
                RebuildReaderTabStrip();
            }
            SyncHubPdfState();
        };
        PdfReader.VisiblePageChanged += pageIndex =>
        {
            ViewModel.CurrentPageIndex = pageIndex;
            if (!_isSwitchingTab &&
                _tabManager.ActiveTab is { IsPdf: true } activePdf &&
                string.Equals(PdfReader.CurrentFilePath, activePdf.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                var (anchorPage, anchorFraction) = PdfReader.GetCurrentScrollAnchor();
                _tabManager.UpdateActivePosition(anchorPage, anchorFraction);
                PersistTabsToSettings();
            }
            else if (!_isSwitchingTab)
            {
                _settingsService.Update(cfg => cfg.LastPdfPageIndex = pageIndex);
            }
            SyncHubPdfState();
        };
        PdfReader.ZoomChanged += zoom =>
        {
            ViewModel.PdfZoomFactor = zoom;
            _settingsService.Update(cfg => cfg.PdfZoomFactor = zoom);
            SyncHubPdfState();
        };
        PdfReader.PdfDarkModeChanged += enabled =>
        {
            ApplyTheme(_isDarkMode, enabled, persist: true);
        };

        // Full-chain wiring: Reading Selection Card -> Dictionary & AI Panes
        PdfReader.DictLookupRequested += HandlePdfDictLookupAsync;
        PdfReader.LiteralTranslateRequested += HandleReaderLiteralTranslate;
        PdfReader.WhyTranslateRequested += HandleReaderWhyTranslate;
        PdfReader.ContextTranslateRequested += HandleReaderContextTranslate;
        PdfReader.WordDeepAnalysisRequested += HandleReaderWordDeepAnalysis;
        PdfReader.ReadAloudRequested += HandleReaderReadAloud;

        ReflowableReader.DictLookupRequested += HandleReflowableDictLookupAsync;
        ReflowableReader.LiteralTranslateRequested += HandleReaderLiteralTranslate;
        ReflowableReader.WhyTranslateRequested += HandleReaderWhyTranslate;
        ReflowableReader.ContextTranslateRequested += HandleReaderContextTranslate;
        ReflowableReader.WordDeepAnalysisRequested += HandleReaderWordDeepAnalysis;
        ReflowableReader.ReadAloudRequested += HandleReaderReadAloud;
        ReflowableReader.ChapterChanged += chapterIndex =>
        {
            if (!_isSwitchingTab && _tabManager.ActiveTab is { IsPdf: false })
            {
                _tabManager.UpdateActivePosition(chapterIndex, ReflowableReader.CurrentScrollRatio);
                PersistTabsToSettings();
            }
            SyncHubPdfState();
        };
        ReflowableReader.ScrollRatioChanged += ratio =>
        {
            if (!_isSwitchingTab && _tabManager.ActiveTab is { IsPdf: false })
            {
                _tabManager.UpdateActivePosition(ReflowableReader.CurrentChapterIndex, ratio);
                PersistTabsToSettings();
            }
        };
        ReflowableReader.ZoomPercentChanged += percent =>
        {
            _settingsService.Update(cfg => cfg.ReflowableZoomPercent = percent);
            SyncHubPdfState();
        };
        ReflowableReader.FileDropped += async path => await OpenDocumentAsync(path);
        ReflowableReader.SelectionActionShortcutTriggered += TriggerPdfSelectionActionFromShortcut;
        ReflowableReader.HostShortcutTriggered += HandleReflowableHostShortcut;

        WebReader.DictLookupRequested += HandleWebDictLookupAsync;
        WebReader.LiteralTranslateRequested += HandleReaderLiteralTranslate;
        WebReader.WhyTranslateRequested += HandleReaderWhyTranslate;
        WebReader.ContextTranslateRequested += HandleReaderContextTranslate;
        WebReader.WordDeepAnalysisRequested += HandleReaderWordDeepAnalysis;
        WebReader.ReadAloudRequested += HandleReaderReadAloud;
        WebReader.SelectionActionShortcutTriggered += TriggerPdfSelectionActionFromShortcut;
        WebReader.HostShortcutTriggered += HandleReflowableHostShortcut;
        WebReader.NavigationStateChanged += HandleWebNavigationStateChanged;
        WebReader.OpenNewWebTabRequested += async url => await OpenWebTabAsync(url);
        WebReader.StartPageSearchRequested += async query => await NavigateActiveWebInputAsync(query);

        // 2. Right Dictionary Pane
        DictPane.AttachServices(_dictionaryRepository, _localDictServer, _lookupHistoryStore, s.AutoPronounceEnabled, s.DictionaryZoomPercent);
        DictPane.SetAutoShowSelectionMenu(s.AutoShowPdfSelectionMenu);
        DictPane.ManageDictionariesRequested += async () => await ShowDictionaryManagerAsync();
        DictPane.LiteralTranslateRequested += HandleReaderLiteralTranslate;
        DictPane.WhyTranslateRequested += HandleReaderWhyTranslate;
        DictPane.ContextTranslateRequested += HandleReaderContextTranslate;
        DictPane.WordDeepAnalysisRequested += HandleReaderWordDeepAnalysis;
        DictPane.ReadAloudRequested += HandleReaderReadAloud;
        _lookupHistoryStore.Changed += LookupHistoryStore_Changed;
        UpdateHistorySummaryIndicators(_lookupHistoryStore.GetSummary());
        UpdateHistoryButtonStyle();
        DictPane.AutoPronounceChanged += enabled =>
        {
            ViewModel.AutoPronounceEnabled = enabled;
            _settingsService.Update(cfg => cfg.AutoPronounceEnabled = enabled);
            SyncHubDictState();
        };
        DictPane.ZoomPercentChanged += percent =>
        {
            ViewModel.DictionaryZoomPercent = percent;
            _settingsService.Update(cfg => cfg.DictionaryZoomPercent = percent);
            SyncHubDictState();
        };

        // 3. Right AI Assistant Pane (Gemini / ChatGPT / DeepSeek)
        GeminiPaneControl.SetAutoShowSelectionMenu(s.AutoShowPdfSelectionMenu);
        GeminiPaneControl.ProviderChanged += provider =>
        {
            ViewModel.SelectedAiProvider = provider;
            _settingsService.Update(cfg => cfg.SelectedAiProvider = provider);
            SyncAiProviderBranding(provider);
            SyncHubGeminiState();
        };
        GeminiPaneControl.CompactModeChanged += enabled =>
        {
            ViewModel.GeminiCompactModeEnabled = enabled;
            _settingsService.Update(cfg => cfg.GeminiCompactModeEnabled = enabled);
            SyncHubGeminiState();
        };
        GeminiPaneControl.InputExpandedChanged += _ => SyncHubGeminiState();
        GeminiPaneControl.ZoomPercentChanged += percent =>
        {
            ViewModel.GeminiZoomPercent = percent;
            _settingsService.Update(cfg => cfg.GeminiZoomPercent = percent);
            SyncHubGeminiState();
        };
        GeminiPaneControl.StatusChanged += status =>
        {
            ViewModel.GeminiStatus = status;
            SyncHubGeminiStatus(status);
        };
        GeminiPaneControl.DictLookupRequested += async (word, ctx) =>
        {
            EnsureToolPaneVisible(0);
            string aiName = AiProviderCatalog.Get(ViewModel.SelectedAiProvider).DisplayName;
            await DictPane.LookupWordAsync(word, source: LookupSource.Ai, context: ctx, sourceLabel: aiName);
        };
        GeminiPaneControl.LiteralTranslateRequested += HandleReaderLiteralTranslate;
        GeminiPaneControl.WhyTranslateRequested += HandleReaderWhyTranslate;
        GeminiPaneControl.ContextTranslateRequested += HandleReaderContextTranslate;
        GeminiPaneControl.WordDeepAnalysisRequested += HandleReaderWordDeepAnalysis;
        GeminiPaneControl.ReadAloudRequested += HandleReaderReadAloud;

        // 4. Global pointer listener (for direct mouse side-button shortcuts XButton1 / XButton2)
        RootGrid.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(RootGrid_GlobalPointerPressed),
            handledEventsToo: true);

        ApplyPdfActionShortcuts(s.PdfActionShortcuts, persist: false);
    }

    private void InitializeRuntimeContentAsync()
    {
        var s = _settingsService.Current;

        DispatcherQueue.TryEnqueue(async () =>
        {
            if (s.DictionaryFolders.Count > 0)
            {
                DictPane.SetBusy(true, "正在扫描本地 MDX 词典…");
                try
                {
                    var loaded = await _dictionaryRepository.ConfigureAndScanAsync(
                        s.DictionaryFolders,
                        s.DisabledDictionaryIds,
                        s.DictionaryOrder);
                    DictPane.UpdateDictionaries(loaded);
                }
                finally
                {
                    DictPane.SetBusy(false);
                }
            }
            else
            {
                DictPane.UpdateDictionaries(Array.Empty<LoadedDictionaryInfo>());
            }

            var initialProvider = AiProviderCatalog.Normalize(s.SelectedAiProvider);
            SyncAiProviderBranding(initialProvider);
            await GeminiPaneControl.InitializeAsync(initialProvider, s.GeminiCompactModeEnabled, s.GeminiZoomPercent);
            SyncHubGeminiState();

            await RestoreInitialReadingSessionAsync(s);
        });
    }

    private bool IsLiveWebReaderActive =>
        WebReader.Visibility == Visibility.Visible && !_isWebReaderModeActive;

    private bool IsReflowableReaderActive =>
        ReflowableReader.Visibility == Visibility.Visible && ReflowableReader.HasDocument;

    private bool HasActiveReadingSelection =>
        IsLiveWebReaderActive
            ? WebReader.HasActiveSelection
            : (IsReflowableReaderActive ? ReflowableReader.HasActiveSelection : PdfReader.HasActiveSelection);

    private async void HandlePdfDictLookupAsync(string word, int pageNumber, string context)
    {
        EnsureToolPaneVisible(0);
        string title = !string.IsNullOrWhiteSpace(ViewModel.DocumentTitle)
            ? ViewModel.DocumentTitle.Trim()
            : (!string.IsNullOrWhiteSpace(PdfReader.CurrentFilePath)
                ? Path.GetFileNameWithoutExtension(PdfReader.CurrentFilePath)
                : "PDF 文档");
        string sourceLabel = pageNumber > 0 ? $"{title} · P.{pageNumber}" : title;
        await DictPane.LookupWordAsync(
            word,
            source: LookupSource.Pdf,
            pdfPageNumber: pageNumber,
            context: context,
            sourceLabel: sourceLabel);
    }

    private async void HandleReflowableDictLookupAsync(string word, int chapterNumber, string context)
    {
        EnsureToolPaneVisible(0);
        var doc = ReflowableReader.CurrentDocument;
        var kind = doc?.Kind ?? ReadingDocumentKind.Text;
        var source = kind switch
        {
            ReadingDocumentKind.Epub => LookupSource.Epub,
            ReadingDocumentKind.Markdown => LookupSource.Markdown,
            ReadingDocumentKind.Clipboard => LookupSource.Clipboard,
            ReadingDocumentKind.Web => LookupSource.Web,
            _ => LookupSource.Text
        };

        string title = doc?.Title?.Trim() ?? string.Empty;
        string sourceLabel = kind switch
        {
            ReadingDocumentKind.Epub => doc is not null && doc.Chapters.Count > 1
                ? $"{title} · 第{chapterNumber}章"
                : $"{title} (EPUB)",
            ReadingDocumentKind.Markdown => string.IsNullOrWhiteSpace(title) ? "Markdown" : $"{title} (MD)",
            ReadingDocumentKind.Clipboard => string.IsNullOrWhiteSpace(title) ? "剪贴板精读" : $"剪贴板 · {title}",
            ReadingDocumentKind.Web => WebNavigationHelper.FormatWebSourceLabel(doc?.Title, doc?.FilePath),
            _ => string.IsNullOrWhiteSpace(title) ? "TXT 文档" : $"{title} (TXT)"
        };

        await DictPane.LookupWordAsync(
            word,
            source: source,
            pdfPageNumber: null,
            context: context,
            sourceLabel: sourceLabel);
    }

    private async void HandleWebDictLookupAsync(string word, string context, string sourceLabel)
    {
        EnsureToolPaneVisible(0);
        await DictPane.LookupWordAsync(
            word,
            source: LookupSource.Web,
            pdfPageNumber: null,
            context: context,
            sourceLabel: sourceLabel);
    }

    private void HandleReaderLiteralTranslate(string text)
    {
        string prompt = GeminiPromptBuilder.BuildLiteralTranslationPrompt(
            text,
            _settingsService.Current.AiPrompts?.LiteralTranslateTemplate);
        EnsureToolPaneVisible(1);
        GeminiPaneControl.SendPrompt(prompt);
    }

    private void HandleReaderWhyTranslate(string text)
    {
        string prompt = GeminiPromptBuilder.BuildWhyTranslationPrompt(
            text,
            _settingsService.Current.AiPrompts?.WhyTranslateTemplate);
        EnsureToolPaneVisible(1);
        GeminiPaneControl.SendPrompt(prompt);
    }

    private void HandleReaderContextTranslate(string text, string context)
    {
        string prompt = GeminiPromptBuilder.BuildPassageTranslationPrompt(
            text,
            context,
            _settingsService.Current.AiPrompts?.ContextTranslateTemplate);
        EnsureToolPaneVisible(1);
        GeminiPaneControl.SendPrompt(prompt);
    }

    private void HandleReaderWordDeepAnalysis(string word, string context)
    {
        string prompt = GeminiPromptBuilder.BuildWordLookupPrompt(
            word,
            context,
            _settingsService.Current.AiPrompts?.WordLookupTemplate);
        EnsureToolPaneVisible(1);
        GeminiPaneControl.SendPrompt(prompt);
    }

    private void HandleReaderReadAloud(string text)
    {
        string prompt = GeminiPromptBuilder.BuildReadAloudPrompt(
            text,
            _settingsService.Current.AiPrompts?.ReadAloudTemplate);
        EnsureToolPaneVisible(1);
        GeminiPaneControl.SendPrompt(prompt);
    }

    private async void HandleReflowableHostShortcut(int vk, bool ctrl, bool shift)
    {
        if (!ctrl || _isModalDialogOpen) return;
        switch (vk)
        {
            case 9: // Ctrl + Tab / Ctrl + Shift + Tab
                if (_tabManager.Count >= 2)
                {
                    await CycleTabAsync(shift ? -1 : 1);
                }
                break;
            case 76 when !shift: // Ctrl + L
                FloatingHubFlyout.Hide();
                await FocusOrOpenWebTabAsync();
                break;
            case 87 when !shift: // Ctrl + W
                if (_tabManager.ActiveTab is not null)
                {
                    await CloseActiveTabAsync();
                }
                break;
            case 188: // Ctrl + ,
                ToggleFloatingHub();
                break;
            case 68 when shift: // Ctrl + Shift + D
                ApplyTheme(!_isDarkMode, _pdfDarkReadingEnabled, persist: true);
                break;
            case 86 when shift: // Ctrl + Shift + V
                FloatingHubFlyout.Hide();
                await OpenClipboardReadingAsync();
                break;
            case 79: // Ctrl + O
                FloatingHubFlyout.Hide();
                await OpenPdfWithPickerAsync();
                break;
            case 75: // Ctrl + K
                FocusDictSearchBox();
                break;
            case 72: // Ctrl + H
                ToggleLookupHistoryWindow();
                break;
            case 49: // Ctrl + 1
                EnsureToolPaneVisible(0);
                break;
            case 50: // Ctrl + 2
                EnsureToolPaneVisible(1);
                break;
            case 51: // Ctrl + 3
                SetThreePaneMode(!_isThreePaneMode, persist: true);
                break;
        }
    }

    private void UpdateServerStatusBanner()
    {
        LoopbackStatusText.Text = _localDictServer.IsRunning
            ? $"127.0.0.1:{_localDictServer.Port}"
            : "本地服务未启动";
    }

    private Grid GetPaneHost(WorkspacePaneKind pane) => pane switch
    {
        WorkspacePaneKind.Pdf => PdfPaneHost,
        WorkspacePaneKind.Dictionary => DictPaneHost,
        WorkspacePaneKind.Gemini => GeminiPaneHost,
        _ => PdfPaneHost
    };

    private double GetThreePaneWeight(WorkspacePaneKind pane) => pane switch
    {
        WorkspacePaneKind.Pdf => _threePanePdfWeight,
        WorkspacePaneKind.Dictionary => _threePaneDictWeight,
        WorkspacePaneKind.Gemini => _threePaneGeminiWeight,
        _ => WorkspaceLayoutHelper.DefaultThreePaneDictWeight
    };

    private void SetThreePaneWeight(WorkspacePaneKind pane, double weight)
    {
        switch (pane)
        {
            case WorkspacePaneKind.Pdf:
                _threePanePdfWeight = weight;
                break;
            case WorkspacePaneKind.Dictionary:
                _threePaneDictWeight = weight;
                break;
            case WorkspacePaneKind.Gemini:
                _threePaneGeminiWeight = weight;
                break;
        }
    }

    private void NormalizeLocalThreePaneWeights()
    {
        var (pdfW, dictW, geminiW) = WorkspaceLayoutHelper.NormalizeThreePaneWeights(
            _threePanePdfWeight,
            _threePaneDictWeight,
            _threePaneGeminiWeight);
        _threePanePdfWeight = pdfW;
        _threePaneDictWeight = dictW;
        _threePaneGeminiWeight = geminiW;
    }

    private void ApplyWorkspaceLayout(bool persist = true, bool immediatePdfResize = false)
    {
        _paneOrder = WorkspaceLayoutHelper.NormalizePaneOrder(_paneOrder);
        NormalizeLocalThreePaneWeights();
        ViewModel.IsThreePaneMode = _isThreePaneMode;

        if (immediatePdfResize)
        {
            PdfReader.RequestImmediateNextResize();
        }

        if (_isThreePaneMode)
        {
            Slot0Column.MinWidth = MinThreePaneWidth;
            Slot1Column.MinWidth = MinThreePaneWidth;
            Slot2Column.MinWidth = MinThreePaneWidth;
            Splitter1Column.Width = new GridLength(SplitterThickness);
            Splitter2Column.Width = new GridLength(SplitterThickness);
            SplitterBar2.Visibility = Visibility.Visible;

            for (int slot = 0; slot < 3; slot++)
            {
                var pane = _paneOrder[slot];
                var host = GetPaneHost(pane);
                Grid.SetColumn(host, slot * 2);
                host.Visibility = Visibility.Visible;

                var col = slot switch
                {
                    0 => Slot0Column,
                    1 => Slot1Column,
                    _ => Slot2Column
                };
                col.Width = new GridLength(GetThreePaneWeight(pane) * 100.0, GridUnitType.Star);
            }

            ApplyHeaderRightClearance(rightmostPane: _paneOrder[2], toolsShareRightmost: false);

            DictHeaderTabStrip.Visibility = Visibility.Collapsed;
            DictHeaderSoloTitle.Visibility = Visibility.Visible;
            GeminiHeaderTabStrip.Visibility = Visibility.Collapsed;
            GeminiHeaderSoloTitle.Visibility = Visibility.Visible;

            HubDictSection.Visibility = Visibility.Visible;
            HubGeminiSection.Visibility = Visibility.Visible;
            HubTwoPanePresetsPanel.Visibility = Visibility.Collapsed;
            HubThreePanePresetsPanel.Visibility = Visibility.Visible;
        }
        else
        {
            Slot0Column.MinWidth = MinTwoPaneWidth;
            Slot1Column.MinWidth = MinTwoPaneWidth;
            Slot2Column.MinWidth = 0;
            Splitter1Column.Width = new GridLength(SplitterThickness);
            Splitter2Column.Width = new GridLength(0);
            Slot2Column.Width = new GridLength(0);
            SplitterBar2.Visibility = Visibility.Collapsed;

            double pdfRatio = Math.Clamp(_splitRatio, 0.25, 0.80);
            double toolsRatio = 1.0 - pdfRatio;

            if (!_isPdfOnRightInTwoPane)
            {
                Grid.SetColumn(PdfPaneHost, 0);
                Grid.SetColumn(DictPaneHost, 2);
                Grid.SetColumn(GeminiPaneHost, 2);
                Slot0Column.Width = new GridLength(pdfRatio * 100.0, GridUnitType.Star);
                Slot1Column.Width = new GridLength(toolsRatio * 100.0, GridUnitType.Star);
                ApplyHeaderRightClearance(rightmostPane: null, toolsShareRightmost: true);
            }
            else
            {
                Grid.SetColumn(DictPaneHost, 0);
                Grid.SetColumn(GeminiPaneHost, 0);
                Grid.SetColumn(PdfPaneHost, 2);
                Slot0Column.Width = new GridLength(toolsRatio * 100.0, GridUnitType.Star);
                Slot1Column.Width = new GridLength(pdfRatio * 100.0, GridUnitType.Star);
                ApplyHeaderRightClearance(rightmostPane: WorkspacePaneKind.Pdf, toolsShareRightmost: false);
            }

            PdfPaneHost.Visibility = Visibility.Visible;
            DictPaneHost.Visibility = ViewModel.ActiveRightTab == 0 ? Visibility.Visible : Visibility.Collapsed;
            GeminiPaneHost.Visibility = ViewModel.ActiveRightTab == 1 ? Visibility.Visible : Visibility.Collapsed;

            DictHeaderTabStrip.Visibility = Visibility.Visible;
            DictHeaderSoloTitle.Visibility = Visibility.Collapsed;
            GeminiHeaderTabStrip.Visibility = Visibility.Visible;
            GeminiHeaderSoloTitle.Visibility = Visibility.Collapsed;

            HubDictSection.Visibility = ViewModel.ActiveRightTab == 0 ? Visibility.Visible : Visibility.Collapsed;
            HubGeminiSection.Visibility = ViewModel.ActiveRightTab == 1 ? Visibility.Visible : Visibility.Collapsed;
            HubTwoPanePresetsPanel.Visibility = Visibility.Visible;
            HubThreePanePresetsPanel.Visibility = Visibility.Collapsed;
        }

        UpdateTabAndModeButtonStyles();

        if (persist)
        {
            PersistWorkspaceLayout();
        }
    }

    private void ApplyHeaderRightClearance(WorkspacePaneKind? rightmostPane, bool toolsShareRightmost)
    {
        var normalPadding = new Thickness(8, 1, 8, 1);
        var fabClearPadding = new Thickness(8, 1, 40, 1);

        PdfPaneHeader.Padding = rightmostPane == WorkspacePaneKind.Pdf ? fabClearPadding : normalPadding;
        DictPaneHeader.Padding = (toolsShareRightmost || rightmostPane == WorkspacePaneKind.Dictionary) ? fabClearPadding : normalPadding;
        GeminiPaneHeader.Padding = (toolsShareRightmost || rightmostPane == WorkspacePaneKind.Gemini) ? fabClearPadding : normalPadding;
    }

    private void PersistWorkspaceLayout()
    {
        _settingsService.Update(s =>
        {
            s.IsThreePaneMode = _isThreePaneMode;
            s.IsPdfOnRightInTwoPane = _isPdfOnRightInTwoPane;
            s.SplitRatio = _splitRatio;
            s.PaneOrder = new List<WorkspacePaneKind>(_paneOrder);
            s.ThreePanePdfWeight = _threePanePdfWeight;
            s.ThreePaneDictWeight = _threePaneDictWeight;
            s.ThreePaneGeminiWeight = _threePaneGeminiWeight;
            s.ActiveRightTab = ViewModel.ActiveRightTab;
        });
    }

    private void SetThreePaneMode(bool enabled, bool persist = true)
    {
        if (_isThreePaneMode == enabled)
        {
            ApplyWorkspaceLayout(persist: persist, immediatePdfResize: false);
            return;
        }

        _isThreePaneMode = enabled;
        ApplyWorkspaceLayout(persist: persist, immediatePdfResize: true);
    }

    private void EnsureToolPaneVisible(int tabIndex)
    {
        int normalized = tabIndex == 1 ? 1 : 0;
        if (_isThreePaneMode)
        {
            if (ViewModel.ActiveRightTab != normalized)
            {
                ViewModel.ActiveRightTab = normalized;
                _settingsService.Update(s => s.ActiveRightTab = normalized);
            }
            return;
        }

        SwitchRightTab(normalized, persist: true);
    }

    private void SwitchRightTab(int tabIndex, bool persist = true)
    {
        int normalized = tabIndex == 1 ? 1 : 0;
        ViewModel.ActiveRightTab = normalized;

        if (!_isThreePaneMode)
        {
            DictPaneHost.Visibility = normalized == 0 ? Visibility.Visible : Visibility.Collapsed;
            GeminiPaneHost.Visibility = normalized == 1 ? Visibility.Visible : Visibility.Collapsed;
            HubDictSection.Visibility = normalized == 0 ? Visibility.Visible : Visibility.Collapsed;
            HubGeminiSection.Visibility = normalized == 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateTabAndModeButtonStyles();

        if (persist)
        {
            _settingsService.Update(s => s.ActiveRightTab = normalized);
        }
    }

    private void UpdateTabAndModeButtonStyles()
    {
        var primaryStyle = Application.Current.Resources["EreadPrimaryButtonStyle"] as Style;
        var inactiveBg = new SolidColorBrush(Colors.Transparent);
        var inactiveFg = ThemeHelper.TextSecondaryBrush(_isDarkMode);
        var inactiveBorder = new SolidColorBrush(Colors.Transparent);

        bool dictActive = !_isThreePaneMode && ViewModel.ActiveRightTab == 0;
        bool geminiActive = !_isThreePaneMode && ViewModel.ActiveRightTab == 1;

        ApplyTabButtonStyle(DictTabButton, isActive: dictActive, primaryStyle, inactiveBg, inactiveFg, inactiveBorder);
        ApplyTabButtonStyle(GeminiTabButton, isActive: geminiActive, primaryStyle, inactiveBg, inactiveFg, inactiveBorder);
        ApplyTabButtonStyle(HubThreePaneToggleButton, isActive: _isThreePaneMode, primaryStyle, inactiveBg, inactiveFg, inactiveBorder);

        ApplyTabButtonStyle(PaneDictTabButton, isActive: ViewModel.ActiveRightTab == 0, primaryStyle, inactiveBg, inactiveFg, inactiveBorder);
        ApplyTabButtonStyle(PaneGeminiTabButton, isActive: ViewModel.ActiveRightTab == 1, primaryStyle, inactiveBg, inactiveFg, inactiveBorder);
        ApplyTabButtonStyle(PaneGeminiViewDictTabButton, isActive: ViewModel.ActiveRightTab == 0, primaryStyle, inactiveBg, inactiveFg, inactiveBorder);
        ApplyTabButtonStyle(PaneGeminiViewGeminiTabButton, isActive: ViewModel.ActiveRightTab == 1, primaryStyle, inactiveBg, inactiveFg, inactiveBorder);

        UpdateHistoryButtonStyle();
    }

    private void ApplyModeToggleButtonStyle(Button button, bool isThreePaneActive)
    {
        if (isThreePaneActive)
        {
            button.Background = ThemeHelper.AccentSoftBgBrush(_isDarkMode);
            button.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
            button.BorderBrush = ThemeHelper.AccentBlueBrush(_isDarkMode);
            button.BorderThickness = new Thickness(1);
        }
        else
        {
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.ForegroundProperty);
            button.ClearValue(Control.BorderBrushProperty);
            button.BorderThickness = new Thickness(1);
        }
    }

    private static void ApplyTabButtonStyle(
        Button button,
        bool isActive,
        Style? primaryStyle,
        SolidColorBrush inactiveBg,
        SolidColorBrush inactiveFg,
        SolidColorBrush inactiveBorder)
    {
        if (isActive)
        {
            button.Style = primaryStyle;
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.ForegroundProperty);
            button.ClearValue(Control.BorderBrushProperty);
        }
        else
        {
            button.Style = null;
            button.Background = inactiveBg;
            button.Foreground = inactiveFg;
            button.BorderBrush = inactiveBorder;
        }
    }

    private void ApplyTheme(bool isDark, bool pdfDarkReadingEnabled, bool persist)
    {
        _isDarkMode = isDark;
        _pdfDarkReadingEnabled = pdfDarkReadingEnabled;
        ViewModel.IsDarkModeEnabled = isDark;
        ViewModel.PdfDarkReadingEnabled = pdfDarkReadingEnabled;

        var theme = isDark ? ElementTheme.Dark : ElementTheme.Light;
        RootGrid.RequestedTheme = theme;
        FloatingHubRoot.RequestedTheme = theme;
        ThemeHelper.ApplyWindowChromeTheme(WindowHandle, _appWindow.TitleBar, isDark);

        HubThemeIcon.Glyph = isDark ? "\uE706" : "\uE708";

        UpdateTabAndModeButtonStyles();
        RebuildReaderTabStrip();
        if (_draggingSplitterIndex < 0)
        {
            ApplySplitterIdleColors(SplitterBar1, SplitterGrip1);
            ApplySplitterIdleColors(SplitterBar2, SplitterGrip2);
        }
        UpdateFabVisualState();

        PdfReader.SetAppTheme(isDark);
        PdfReader.SetDarkMode(pdfDarkReadingEnabled);
        ReflowableReader.SetDarkMode(isDark);
        WebReader.SetDarkMode(isDark);
        DictPane.SetDarkMode(isDark);
        GeminiPaneControl.SetDarkMode(isDark);
        _historyWindow?.SetDarkMode(isDark);
        UpdateWebToolbarState();

        SyncFloatingHubState();

        if (persist)
        {
            _settingsService.Update(s =>
            {
                s.IsDarkModeEnabled = isDark;
                s.PdfDarkReadingEnabled = pdfDarkReadingEnabled;
            });
        }
    }

    private void ApplySplitterIdleColors(Border bar, Border grip)
    {
        bar.Background = ThemeHelper.SplitterIdleBgBrush(_isDarkMode);
        grip.Background = ThemeHelper.SplitterGripIdleBrush(_isDarkMode);
    }

    private void SyncFloatingHubState()
    {
        SyncHubWindowButtons();
        SyncHubPdfState();
        SyncHubDictState();
        SyncHubGeminiState();
    }

    private void SyncHubWindowButtons()
    {
        bool isMaximized = _appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Maximized;
        HubMaximizeIcon.Glyph = isMaximized ? "\uE923" : "\uE922";
        HubFullScreenIcon.Glyph = _isFullScreen ? "\uE73F" : "\uE740";
    }

    private void SyncHubPdfState()
    {
        if (IsLiveWebReaderActive)
        {
            string title = string.IsNullOrWhiteSpace(WebReader.CurrentPageTitle)
                ? "英文精读起始页"
                : WebReader.CurrentPageTitle;

            HubDocumentTitleText.Text = title;
            ToolTipService.SetToolTip(HubDocumentTitleText, WebReader.CurrentExternalUrl ?? title);

            HubPdfNavZoomGrid.Visibility = Visibility.Collapsed;
            HubPdfDarkModeButton.Visibility = Visibility.Collapsed;
            PdfHeaderTocButton.Visibility = Visibility.Collapsed;

            HubPdfPageSummaryText.Text = "网页";
            PdfHeaderStatusText.Text = title;
            UpdatePdfSelectionMenuToggleButton();
            return;
        }

        if (IsReflowableReaderActive && ReflowableReader.CurrentDocument is { } doc)
        {
            bool multiChapter = doc.Chapters.Count > 1;
            string currentChapTitle = ReflowableReader.CurrentChapterIndex >= 0 &&
                                      ReflowableReader.CurrentChapterIndex < doc.Chapters.Count
                ? doc.Chapters[ReflowableReader.CurrentChapterIndex].Title
                : string.Empty;

            HubDocumentTitleText.Text = doc.Title;
            ToolTipService.SetToolTip(HubDocumentTitleText, doc.Title);

            HubPdfNavZoomGrid.Visibility = Visibility.Visible;
            HubPdfDarkModeButton.Visibility = Visibility.Collapsed;
            PdfHeaderTocButton.Visibility = doc.HasToc ? Visibility.Visible : Visibility.Collapsed;

            string kindTag = doc.Kind switch
            {
                ReadingDocumentKind.Epub => "EPUB",
                ReadingDocumentKind.Markdown => "MD",
                ReadingDocumentKind.Text => "TXT",
                ReadingDocumentKind.Clipboard => "剪贴板",
                ReadingDocumentKind.Web => "阅读模式",
                _ => "文档"
            };

            HubPdfPageSummaryText.Text = multiChapter
                ? $"第 {ReflowableReader.CurrentChapterIndex + 1} / {doc.Chapters.Count} 章"
                : kindTag;

            PdfHeaderStatusText.Text = multiChapter
                ? $"{doc.Title} · {ReflowableReader.CurrentChapterIndex + 1}/{doc.Chapters.Count}" +
                  (string.IsNullOrWhiteSpace(currentChapTitle) ? string.Empty : $" · {currentChapTitle}")
                : doc.Title;

            HubPageCountText.Text = $"/ {doc.Chapters.Count}";
            if (HubPageNumberInput.FocusState == FocusState.Unfocused)
            {
                HubPageNumberInput.Text = (ReflowableReader.CurrentChapterIndex + 1).ToString();
            }
            HubPdfZoomPercentButton.Content = $"{ReflowableReader.ZoomPercent}%";

            UpdatePdfSelectionMenuToggleButton();
            return;
        }

        bool hasDoc = PdfReader.HasDocument;
        HubDocumentTitleText.Text = hasDoc ? ViewModel.DocumentTitle : "未打开文档";
        ToolTipService.SetToolTip(HubDocumentTitleText, hasDoc ? ViewModel.DocumentTitle : "未打开文档");

        HubPdfNavZoomGrid.Visibility = hasDoc ? Visibility.Visible : Visibility.Collapsed;
        HubPdfDarkModeButton.Visibility = Visibility.Visible;
        PdfHeaderTocButton.Visibility = Visibility.Collapsed;

        HubPdfPageSummaryText.Text = hasDoc
            ? $"{PdfReader.CurrentPageIndex + 1} / {PdfReader.PageCount}"
            : "未打开";
        PdfHeaderStatusText.Text = hasDoc
            ? $"{ViewModel.DocumentTitle} · {PdfReader.CurrentPageIndex + 1}/{PdfReader.PageCount}"
            : string.Empty;

        if (hasDoc)
        {
            HubPageCountText.Text = $"/ {PdfReader.PageCount}";
            if (HubPageNumberInput.FocusState == FocusState.Unfocused)
            {
                HubPageNumberInput.Text = (PdfReader.CurrentPageIndex + 1).ToString();
            }
            HubPdfZoomPercentButton.Content = $"{(int)Math.Round(PdfReader.ZoomFactor * 100)}%";
        }

        HubPdfDarkModeButton.Content = _pdfDarkReadingEnabled ? "反色:开" : "反色:关";
        if (_pdfDarkReadingEnabled)
        {
            HubPdfDarkModeButton.Background = ThemeHelper.AccentSoftBgBrush(_isDarkMode);
            HubPdfDarkModeButton.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
            HubPdfDarkModeButton.BorderBrush = ThemeHelper.AccentBlueBrush(_isDarkMode);
        }
        else
        {
            HubPdfDarkModeButton.ClearValue(Control.BackgroundProperty);
            HubPdfDarkModeButton.ClearValue(Control.ForegroundProperty);
            HubPdfDarkModeButton.ClearValue(Control.BorderBrushProperty);
        }

        UpdatePdfSelectionMenuToggleButton();
    }

    private void UpdatePdfSelectionMenuToggleButton()
    {
        if (PdfHeaderSelectionMenuToggleButton is null)
        {
            return;
        }

        bool autoShow = PdfReader.AutoShowSelectionMenu;
        PdfHeaderSelectionMenuToggleButton.Content = autoShow ? "高亮菜单:开" : "高亮菜单:关";
        ApplyModeToggleButtonStyle(PdfHeaderSelectionMenuToggleButton, !autoShow);
        ToolTipService.SetToolTip(
            PdfHeaderSelectionMenuToggleButton,
            autoShow
                ? "点击关闭全局划词自动弹出高亮菜单（阅读区/离线词典/AI 助手同步生效；关闭后快捷键仍生效，右键选区可临时呼出）"
                : "已关闭全局划词自动弹出高亮菜单（快捷键仍生效，三栏右键选区均可临时呼出；点击恢复自动弹出）");
    }

    private void PdfHeaderSelectionMenuToggleButton_Click(object sender, RoutedEventArgs e)
    {
        bool next = !PdfReader.AutoShowSelectionMenu;
        PdfReader.SetAutoShowSelectionMenu(next, showFeedback: !IsReflowableReaderActive && !IsLiveWebReaderActive);
        ReflowableReader.SetAutoShowSelectionMenu(next, showFeedback: IsReflowableReaderActive);
        WebReader.SetAutoShowSelectionMenu(next, showFeedback: IsLiveWebReaderActive);
        DictPane.SetAutoShowSelectionMenu(next);
        GeminiPaneControl.SetAutoShowSelectionMenu(next);
        _settingsService.Update(cfg => cfg.AutoShowPdfSelectionMenu = next);
        UpdatePdfSelectionMenuToggleButton();
    }

    private void PdfHeaderTocButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsReflowableReaderActive)
        {
            ReflowableReader.ToggleTocOverlay();
        }
    }

    private void SyncHubDictState()
    {
        bool autoPronounce = DictPane.AutoPronounceEnabled;
        HubAutoPronounceButton.Content = autoPronounce ? "发音:开" : "发音:关";
        if (autoPronounce)
        {
            HubAutoPronounceButton.Background = ThemeHelper.AccentSoftBgBrush(_isDarkMode);
            HubAutoPronounceButton.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
        }
        else
        {
            HubAutoPronounceButton.ClearValue(Control.BackgroundProperty);
            HubAutoPronounceButton.ClearValue(Control.ForegroundProperty);
        }

        HubDictZoomPercentButton.Content = $"{DictPane.ZoomPercent}%";
    }

    private void SyncHubGeminiState()
    {
        var providerInfo = AiProviderCatalog.Get(ViewModel.SelectedAiProvider);
        bool supportsCompact = providerInfo.SupportsCompactMode;
        bool compact = GeminiPaneControl.CompactModeEnabled;

        HubGeminiCompactButton.Visibility = supportsCompact ? Visibility.Visible : Visibility.Collapsed;
        HubGeminiCompactButton.Content = compact ? "精简:开" : "精简:关";
        if (compact)
        {
            HubGeminiCompactButton.Background = ThemeHelper.AccentSoftBgBrush(_isDarkMode);
            HubGeminiCompactButton.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
        }
        else
        {
            HubGeminiCompactButton.ClearValue(Control.BackgroundProperty);
            HubGeminiCompactButton.ClearValue(Control.ForegroundProperty);
        }

        HubGeminiExpandInputButton.Visibility = (supportsCompact && compact) ? Visibility.Visible : Visibility.Collapsed;
        HubGeminiExpandInputButton.Content = GeminiPaneControl.InputExpanded ? "收起输入" : "展开输入";
        HubGeminiZoomPercentButton.Content = $"{GeminiPaneControl.ZoomPercent}%";
        SyncAiProviderBranding(providerInfo.Kind);
        SyncHubGeminiStatus(GeminiPaneControl.LastStatus);
    }

    private void SyncAiProviderBranding(AiProviderKind provider)
    {
        var info = AiProviderCatalog.Get(provider);
        string name = info.DisplayName;
        var accentBrush = CreateBrushFromHex(info.AccentHex);

        PaneGeminiTabButton.Content = name;
        PaneGeminiViewGeminiTabButton.Content = name;
        GeminiTabButton.Content = name;
        GeminiHeaderSoloTitleText.Text = name;
        GeminiHeaderAccentDot.Background = accentBrush;
        AiProviderSwitcherText.Text = name;
        AiProviderSwitcherDot.Background = accentBrush;
        HubAiSectionTitleText.Text = name;

        MenuAiProviderGemini.IsChecked = provider == AiProviderKind.Gemini;
        MenuAiProviderChatGpt.IsChecked = provider == AiProviderKind.ChatGpt;
        MenuAiProviderDeepSeek.IsChecked = provider == AiProviderKind.DeepSeek;

        ApplyModeToggleButtonStyle(HubAiGeminiButton, provider == AiProviderKind.Gemini);
        ApplyModeToggleButtonStyle(HubAiChatGptButton, provider == AiProviderKind.ChatGpt);
        ApplyModeToggleButtonStyle(HubAiDeepSeekButton, provider == AiProviderKind.DeepSeek);
    }

    private static SolidColorBrush CreateBrushFromHex(string hex)
    {
        string clean = hex.TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, b));
        }

        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 139, 92, 246));
    }

    private static AiProviderKind ParseAiProviderTag(object? tag) => tag?.ToString() switch
    {
        "ChatGpt" => AiProviderKind.ChatGpt,
        "DeepSeek" => AiProviderKind.DeepSeek,
        _ => AiProviderKind.Gemini
    };

    private void AiProviderMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
        {
            SwitchAiProvider(ParseAiProviderTag(fe.Tag));
        }
    }

    private void HubAiProviderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
        {
            SwitchAiProvider(ParseAiProviderTag(fe.Tag));
        }
    }

    private void SwitchAiProvider(AiProviderKind provider)
    {
        var normalized = AiProviderCatalog.Normalize(provider);
        ViewModel.SelectedAiProvider = normalized;
        _settingsService.Update(s => s.SelectedAiProvider = normalized);
        SyncAiProviderBranding(normalized);
        GeminiPaneControl.SetProvider(normalized, notify: false);
        SyncHubGeminiState();
    }

    private void SyncHubGeminiStatus(GeminiWebStatus status)
    {
        HubGeminiStatusText.Text = status.Message ?? status.Kind.ToString();
        var (bg, fg) = status.Kind switch
        {
            GeminiWebStatusKind.Sent => ThemeHelper.StatusSuccessColors(_isDarkMode),
            GeminiWebStatusKind.Sending or GeminiWebStatusKind.Loading => ThemeHelper.StatusInfoColors(_isDarkMode),
            GeminiWebStatusKind.NeedsAction => ThemeHelper.StatusWarnColors(_isDarkMode),
            _ => ThemeHelper.StatusNeutralColors(_isDarkMode)
        };
        HubGeminiStatusPill.Background = bg;
        HubGeminiStatusText.Foreground = fg;
    }

    public async Task OpenPdfWithPickerAsync()
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        foreach (string ext in SupportedReadingFormats.AllExtensions)
        {
            picker.FileTypeFilter.Add(ext);
        }
        InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            await OpenDocumentAsync(file.Path);
        }
    }

    private async Task RestoreInitialReadingSessionAsync(AppSettings s)
    {
        bool restoredFromTabs = false;

        await _tabOperationLock.WaitAsync();
        try
        {
            var active = _tabManager.RestoreFromPersisted(
                s.OpenTabs,
                s.ActiveTabId,
                File.Exists,
                _clipboardTabStorage.TryLoadText);

            _clipboardTabStorage.PruneOrphans(_tabManager.Tabs.Select(t => t.ClipboardStorageKey));

            if (active is not null)
            {
                restoredFromTabs = true;
                await DisplayActiveTabLockedAsync();
                PersistTabsToSettings();
            }
        }
        finally
        {
            _tabOperationLock.Release();
        }

        if (restoredFromTabs)
        {
            return;
        }

        // Legacy fallback when upgrading from versions without OpenTabs
        string? lastDocPath = !string.IsNullOrWhiteSpace(s.LastDocumentPath)
            ? s.LastDocumentPath
            : s.LastPdfPath;

        if (!string.IsNullOrWhiteSpace(lastDocPath) &&
            File.Exists(lastDocPath) &&
            SupportedReadingFormats.IsSupportedFile(lastDocPath))
        {
            if (SupportedReadingFormats.IsPdf(lastDocPath))
            {
                await OpenDocumentAsync(lastDocPath, s.LastPdfPageIndex);
            }
            else
            {
                await OpenDocumentAsync(lastDocPath, s.LastReflowableChapterIndex, s.LastReflowableScrollRatio);
            }
        }
    }

    public async Task OpenDocumentAsync(string filePath, int initialPageOrChapter = 0, double initialScrollRatio = 0.0)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ShowReaderToast("文档文件不存在或已被移动");
            return;
        }

        var kind = SupportedReadingFormats.GetKind(filePath);
        if (kind == ReadingDocumentKind.None)
        {
            ShowReaderToast("暂不支持该文件格式（支持 PDF / EPUB / TXT / Markdown）");
            return;
        }

        await _tabOperationLock.WaitAsync();
        try
        {
            CaptureActiveTabPosition();
            var (tab, createdNew) = _tabManager.OpenOrActivateFile(
                filePath,
                kind,
                title: null,
                initialPositionIndex: initialPageOrChapter,
                initialScrollRatio: initialScrollRatio);

            bool ok = await DisplayActiveTabLockedAsync();
            if (!ok && createdNew)
            {
                _tabManager.CloseTab(tab.TabId);
                await DisplayActiveTabLockedAsync();
            }
            PersistTabsToSettings();
        }
        finally
        {
            _tabOperationLock.Release();
        }
    }

    public async Task OpenClipboardReadingAsync()
    {
        string text;
        try
        {
            var pkg = Clipboard.GetContent();
            if (pkg is null || !pkg.Contains(StandardDataFormats.Text))
            {
                ShowReaderToast("剪贴板中没有文本内容");
                return;
            }

            text = await pkg.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowReaderToast("剪贴板文本为空");
                return;
            }
        }
        catch (Exception ex)
        {
            ShowReaderToast($"读取剪贴板失败：{ex.Message}");
            return;
        }

        await _tabOperationLock.WaitAsync();
        try
        {
            CaptureActiveTabPosition();
            var (tab, createdNew) = _tabManager.OpenOrActivateClipboard(text);
            if (createdNew && !string.IsNullOrWhiteSpace(tab.ClipboardText))
            {
                tab.ClipboardStorageKey = _clipboardTabStorage.SaveText(tab.TabId, tab.ClipboardText);
            }

            bool ok = await DisplayActiveTabLockedAsync();
            if (ok)
            {
                PersistTabsToSettings();
                ReflowableReader.ShowToast(createdNew
                    ? "已从剪贴板新建精读标签"
                    : "已切换到相同的剪贴板标签");
            }
        }
        finally
        {
            _tabOperationLock.Release();
        }
    }

    private async Task ActivateTabByIdAsync(string tabId)
    {
        await _tabOperationLock.WaitAsync();
        try
        {
            if (string.Equals(_tabManager.ActiveTabId, tabId, StringComparison.Ordinal))
            {
                return;
            }

            CaptureActiveTabPosition();
            if (!_tabManager.Activate(tabId))
            {
                return;
            }

            await DisplayActiveTabLockedAsync();
            PersistTabsToSettings();
        }
        finally
        {
            _tabOperationLock.Release();
        }
    }

    private async Task CycleTabAsync(int step)
    {
        await _tabOperationLock.WaitAsync();
        try
        {
            if (_tabManager.Count < 2) return;
            CaptureActiveTabPosition();
            _tabManager.CycleActive(step);
            await DisplayActiveTabLockedAsync();
            PersistTabsToSettings();
        }
        finally
        {
            _tabOperationLock.Release();
        }
    }

    private async Task CloseActiveTabAsync()
    {
        string? activeId = _tabManager.ActiveTabId;
        if (!string.IsNullOrEmpty(activeId))
        {
            await CloseTabAsync(activeId);
        }
    }

    private async Task CloseTabAsync(string tabId)
    {
        await _tabOperationLock.WaitAsync();
        try
        {
            if (!string.Equals(_tabManager.ActiveTabId, tabId, StringComparison.Ordinal))
            {
                CaptureActiveTabPosition();
            }

            var (removed, nextActive, activeChanged) = _tabManager.CloseTab(tabId);
            if (removed is null) return;

            if (removed.IsClipboard)
            {
                _clipboardTabStorage.Delete(removed.ClipboardStorageKey);
            }

            // Release underlying file handles if the closed tab was currently loaded in a reader host
            if (removed.IsPdf &&
                PdfReader.HasDocument &&
                string.Equals(PdfReader.CurrentFilePath, removed.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                await PdfReader.CloseDocumentAsync();
                ViewModel.DocumentTitle = string.Empty;
                ViewModel.PageCount = 0;
                ViewModel.CurrentPageIndex = 0;
            }
            else if (removed.IsWeb &&
                     string.Equals(_loadedWebTabId, removed.TabId, StringComparison.Ordinal))
            {
                _loadedWebTabId = null;
                if (_isWebReaderModeActive)
                {
                    _isWebReaderModeActive = false;
                    ReflowableReader.CloseCurrentDocument();
                    _loadedReflowableTabId = null;
                }
                WebReader.ClearSelection(notifyWebView: false);
            }
            else if (!removed.IsPdf &&
                     !removed.IsWeb &&
                     string.Equals(_loadedReflowableTabId, removed.TabId, StringComparison.Ordinal))
            {
                ReflowableReader.CloseCurrentDocument();
                _loadedReflowableTabId = null;
            }

            if (nextActive is null)
            {
                _isWebReaderModeActive = false;
                _loadedWebTabId = null;
                WebToolbarBorder.Visibility = Visibility.Collapsed;
                WebReader.ClearSelection(notifyWebView: false);
                WebReader.Visibility = Visibility.Collapsed;
                ReflowableReader.CloseCurrentDocument();
                _loadedReflowableTabId = null;
                ReflowableReader.Visibility = Visibility.Collapsed;
                if (PdfReader.HasDocument)
                {
                    await PdfReader.CloseDocumentAsync();
                    ViewModel.DocumentTitle = string.Empty;
                    ViewModel.PageCount = 0;
                    ViewModel.CurrentPageIndex = 0;
                }
                PdfReader.Visibility = Visibility.Visible;
                RebuildReaderTabStrip();
                SyncHubPdfState();
            }
            else if (activeChanged)
            {
                await DisplayActiveTabLockedAsync();
            }
            else
            {
                RebuildReaderTabStrip();
                SyncHubPdfState();
            }

            PersistTabsToSettings();
        }
        finally
        {
            _tabOperationLock.Release();
        }
    }

    public async Task OpenWebTabAsync(string? url = null, bool focusAddressBar = false)
    {
        await _tabOperationLock.WaitAsync();
        try
        {
            CaptureActiveTabPosition();
            _tabManager.OpenWebTab(url);
            await DisplayActiveTabLockedAsync();
            PersistTabsToSettings();
        }
        finally
        {
            _tabOperationLock.Release();
        }

        if (focusAddressBar)
        {
            FocusWebAddressBox();
        }
    }

    private async Task FocusOrOpenWebTabAsync()
    {
        if (_tabManager.ActiveTab is { IsWeb: true })
        {
            FocusWebAddressBox();
            return;
        }

        await OpenWebTabAsync(url: null, focusAddressBar: true);
    }

    private void FocusWebAddressBox()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (WebToolbarBorder.Visibility == Visibility.Visible)
            {
                WebAddressBox.Focus(FocusState.Programmatic);
                WebAddressBox.SelectAll();
            }
        });
    }

    private async Task<bool> DisplayActiveTabLockedAsync()
    {
        _isWebReaderModeActive = false;
        var tab = _tabManager.ActiveTab;
        if (tab is null)
        {
            WebToolbarBorder.Visibility = Visibility.Collapsed;
            WebReader.Visibility = Visibility.Collapsed;
            ReflowableReader.Visibility = Visibility.Collapsed;
            PdfReader.Visibility = Visibility.Visible;
            RebuildReaderTabStrip();
            SyncHubPdfState();
            return true;
        }

        _isSwitchingTab = true;
        try
        {
            if (tab.IsWeb)
            {
                PdfReader.ClearSelection();
                ReflowableReader.ClearSelection();
                PdfReader.Visibility = Visibility.Collapsed;
                ReflowableReader.Visibility = Visibility.Collapsed;
                WebToolbarBorder.Visibility = Visibility.Visible;
                WebReader.Visibility = Visibility.Visible;

                bool alreadyLoaded = string.Equals(_loadedWebTabId, tab.TabId, StringComparison.Ordinal);
                if (!alreadyLoaded)
                {
                    _loadedWebTabId = tab.TabId;
                    await WebReader.NavigateToUrlOrStartPageAsync(tab.Url);
                }

                UpdateWebToolbarState();
                RebuildReaderTabStrip();
                SyncHubPdfState();
                return true;
            }

            WebToolbarBorder.Visibility = Visibility.Collapsed;
            WebReader.ClearSelection(notifyWebView: false);
            WebReader.Visibility = Visibility.Collapsed;

            if (tab.IsPdf)
            {
                ReflowableReader.ClearSelection();
                ReflowableReader.Visibility = Visibility.Collapsed;
                PdfReader.Visibility = Visibility.Visible;

                bool alreadyLoaded = PdfReader.HasDocument &&
                                     !string.IsNullOrWhiteSpace(tab.FilePath) &&
                                     string.Equals(PdfReader.CurrentFilePath, tab.FilePath, StringComparison.OrdinalIgnoreCase);

                if (alreadyLoaded)
                {
                    ViewModel.DocumentTitle = tab.Title;
                    ViewModel.PageCount = PdfReader.PageCount;
                    ViewModel.CurrentPageIndex = PdfReader.CurrentPageIndex;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(tab.FilePath) || !File.Exists(tab.FilePath))
                    {
                        ShowReaderToast("PDF 文件不存在或已被移动");
                        return false;
                    }

                    bool ok = await PdfReader.OpenPdfAsync(
                        tab.FilePath,
                        initialPageIndex: tab.PositionIndex,
                        initialZoom: _settingsService.Current.PdfZoomFactor,
                        initialPageFraction: tab.ScrollRatio);
                    if (!ok)
                    {
                        return false;
                    }
                }

                RebuildReaderTabStrip();
                SyncHubPdfState();
                return true;
            }
            else
            {
                PdfReader.ClearSelection();
                PdfReader.Visibility = Visibility.Collapsed;
                ReflowableReader.Visibility = Visibility.Visible;

                bool alreadyLoaded = ReflowableReader.HasDocument &&
                                     string.Equals(_loadedReflowableTabId, tab.TabId, StringComparison.Ordinal);

                if (alreadyLoaded)
                {
                    _localDictServer.SetActiveReaderDocument(ReflowableReader.CurrentDocument);
                }
                else
                {
                    try
                    {
                        LoadedReflowableDocument doc;
                        if (tab.IsClipboard)
                        {
                            string raw = tab.ClipboardText
                                         ?? _clipboardTabStorage.TryLoadText(tab.ClipboardStorageKey)
                                         ?? string.Empty;
                            tab.ClipboardText = raw;
                            doc = TextAndMarkdownLoader.LoadFromClipboardText(raw, tab.Title);
                        }
                        else if (tab.Kind == ReadingDocumentKind.Epub)
                        {
                            if (string.IsNullOrWhiteSpace(tab.FilePath) || !File.Exists(tab.FilePath))
                            {
                                ShowReaderToast("EPUB 文件不存在或已被移动");
                                return false;
                            }
                            doc = await Task.Run(() => EpubDocumentLoader.LoadFromFile(tab.FilePath));
                            _tabManager.UpdateTabTitle(tab.TabId, doc.Title);
                        }
                        else
                        {
                            if (string.IsNullOrWhiteSpace(tab.FilePath) || !File.Exists(tab.FilePath))
                            {
                                ShowReaderToast("文档文件不存在或已被移动");
                                return false;
                            }
                            doc = await Task.Run(() => TextAndMarkdownLoader.LoadFromFile(tab.FilePath));
                            _tabManager.UpdateTabTitle(tab.TabId, doc.Title);
                        }

                        _loadedReflowableTabId = tab.TabId;
                        await ReflowableReader.OpenDocumentAsync(doc, tab.PositionIndex, tab.ScrollRatio);
                    }
                    catch (Exception ex)
                    {
                        _loadedReflowableTabId = null;
                        ShowReaderToast($"打开文档失败：{ex.Message}");
                        return false;
                    }
                }

                RebuildReaderTabStrip();
                SyncHubPdfState();
                return true;
            }
        }
        finally
        {
            _isSwitchingTab = false;
        }
    }

    private void CaptureActiveTabPosition()
    {
        if (_isSwitchingTab) return;
        var active = _tabManager.ActiveTab;
        if (active is null) return;

        if (active.IsPdf)
        {
            if (PdfReader.HasDocument &&
                string.Equals(PdfReader.CurrentFilePath, active.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                var (pageIdx, fraction) = PdfReader.GetCurrentScrollAnchor();
                _tabManager.UpdateActivePosition(pageIdx, fraction);
            }
        }
        else if (ReflowableReader.HasDocument &&
                 string.Equals(_loadedReflowableTabId, active.TabId, StringComparison.Ordinal))
        {
            _tabManager.UpdateActivePosition(ReflowableReader.CurrentChapterIndex, ReflowableReader.CurrentScrollRatio);
        }
    }

    private void PersistTabsToSettings(bool immediate = false)
    {
        var exported = _tabManager.ExportPersistedTabs();
        string? activeId = _tabManager.ActiveTabId;
        var active = _tabManager.ActiveTab;

        _settingsService.Update(cfg =>
        {
            cfg.OpenTabs = exported;
            cfg.ActiveTabId = activeId;

            if (active is not null && !active.IsClipboard && !string.IsNullOrWhiteSpace(active.FilePath))
            {
                cfg.LastDocumentPath = active.FilePath;
                if (active.IsPdf)
                {
                    cfg.LastPdfPath = active.FilePath;
                    cfg.LastPdfPageIndex = active.PositionIndex;
                }
                else
                {
                    cfg.LastReflowableChapterIndex = active.PositionIndex;
                    cfg.LastReflowableScrollRatio = active.ScrollRatio;
                }
            }
            else if (exported.Count == 0)
            {
                cfg.LastDocumentPath = null;
                cfg.LastPdfPath = null;
                cfg.LastPdfPageIndex = 0;
                cfg.LastReflowableChapterIndex = 0;
                cfg.LastReflowableScrollRatio = 0;
            }
        }, immediate: immediate);
    }

    private void RebuildReaderTabStrip()
    {
        if (ReaderTabStripBorder is null || ReaderTabsPanel is null)
        {
            return;
        }

        if (!_tabManager.ShouldShowTabBar)
        {
            ReaderTabStripBorder.Visibility = Visibility.Collapsed;
            ReaderTabsPanel.Children.Clear();
            return;
        }

        ReaderTabStripBorder.Visibility = Visibility.Visible;
        ReaderTabsPanel.Children.Clear();

        FrameworkElement? activeTabElement = null;
        var handCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);

        foreach (var tab in _tabManager.Tabs)
        {
            bool isActive = string.Equals(tab.TabId, _tabManager.ActiveTabId, StringComparison.Ordinal);
            string tabId = tab.TabId;

            var tabBorder = new Border
            {
                Height = 24,
                MaxWidth = 192,
                MinWidth = 68,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 0, 3, 0),
                Background = isActive
                    ? ThemeHelper.AccentSoftBgBrush(_isDarkMode)
                    : new SolidColorBrush(Colors.Transparent),
                BorderBrush = isActive
                    ? ThemeHelper.AccentBlueBrush(_isDarkMode)
                    : new SolidColorBrush(Colors.Transparent)
            };
            SetProtectedCursor(tabBorder, handCursor);

            var contentGrid = new Grid
            {
                ColumnSpacing = 5,
                VerticalAlignment = VerticalAlignment.Center
            };
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var kindDot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Center,
                Background = GetTabKindDotBrush(tab.Kind)
            };
            Grid.SetColumn(kindDot, 0);
            contentGrid.Children.Add(kindDot);

            var titleBlock = new TextBlock
            {
                Text = tab.Title,
                FontSize = 11,
                FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = isActive
                    ? ThemeHelper.AccentSoftFgBrush(_isDarkMode)
                    : ThemeHelper.TextSecondaryBrush(_isDarkMode),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleBlock, 1);
            contentGrid.Children.Add(titleBlock);

            var closeButton = new Button
            {
                Width = 18,
                Height = 18,
                MinWidth = 18,
                MinHeight = 18,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Opacity = isActive ? 0.85 : 0.62,
                Content = new FontIcon
                {
                    Glyph = "\uE711",
                    FontSize = 8.5,
                    Foreground = isActive
                        ? ThemeHelper.AccentSoftFgBrush(_isDarkMode)
                        : ThemeHelper.TextMutedBrush(_isDarkMode)
                }
            };
            ToolTipService.SetToolTip(closeButton, "关闭标签 (Ctrl+W)");
            closeButton.Click += async (_, _) => await CloseTabAsync(tabId);
            Grid.SetColumn(closeButton, 2);
            contentGrid.Children.Add(closeButton);

            tabBorder.Child = contentGrid;

            string kindLabel = tab.Kind switch
            {
                ReadingDocumentKind.Pdf => "PDF",
                ReadingDocumentKind.Epub => "EPUB",
                ReadingDocumentKind.Markdown => "Markdown",
                ReadingDocumentKind.Text => "TXT",
                ReadingDocumentKind.Clipboard => "剪贴板精读",
                ReadingDocumentKind.Web => "网页精读",
                _ => "文档"
            };
            string tip = tab.IsClipboard
                ? $"{tab.Title}\n[{kindLabel}]  Ctrl+Tab 切换 · Ctrl+W 关闭"
                : tab.IsWeb
                    ? $"{tab.Title}\n[{kindLabel}] {(string.IsNullOrWhiteSpace(tab.Url) ? "起始页" : tab.Url)}"
                    : $"{tab.Title}\n[{kindLabel}] {tab.FilePath}";
            ToolTipService.SetToolTip(tabBorder, tip);

            tabBorder.PointerEntered += (_, _) =>
            {
                if (!isActive)
                {
                    tabBorder.Background = ThemeHelper.StatusNeutralColors(_isDarkMode).Bg;
                    closeButton.Opacity = 0.9;
                }
            };
            tabBorder.PointerExited += (_, _) =>
            {
                if (!isActive)
                {
                    tabBorder.Background = new SolidColorBrush(Colors.Transparent);
                    closeButton.Opacity = 0.62;
                }
            };
            tabBorder.PointerPressed += (_, args) =>
            {
                if (!args.GetCurrentPoint(tabBorder).Properties.IsLeftButtonPressed) return;
                if (IsInsideButton(args.OriginalSource as DependencyObject)) return;
                args.Handled = true;
                _ = ActivateTabByIdAsync(tabId);
            };

            ReaderTabsPanel.Children.Add(tabBorder);
            if (isActive)
            {
                activeTabElement = tabBorder;
            }
        }

        if (activeTabElement is not null)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    activeTabElement.StartBringIntoView();
                }
                catch
                {
                    // Ignore if visual tree changed before bring-into-view
                }
            });
        }
    }

    private SolidColorBrush GetTabKindDotBrush(ReadingDocumentKind kind) => kind switch
    {
        ReadingDocumentKind.Pdf => ThemeHelper.AccentBlueBrush(_isDarkMode),
        ReadingDocumentKind.Epub => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 16, 185, 129)),
        ReadingDocumentKind.Clipboard => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 158, 11)),
        ReadingDocumentKind.Web => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 139, 92, 246)),
        _ => ThemeHelper.TextMutedBrush(_isDarkMode)
    };

    private void HandleWebNavigationStateChanged(string? externalUrl, string pageTitle)
    {
        if (_tabManager.ActiveTab is { IsWeb: true } activeWeb &&
            string.Equals(_loadedWebTabId, activeWeb.TabId, StringComparison.Ordinal))
        {
            bool changed = !string.Equals(activeWeb.Url, externalUrl, StringComparison.Ordinal) ||
                           !string.Equals(activeWeb.Title, pageTitle, StringComparison.Ordinal);
            if (changed)
            {
                _tabManager.UpdateTabWebLocation(activeWeb.TabId, externalUrl, pageTitle);
                RebuildReaderTabStrip();
                PersistTabsToSettings();
            }
        }

        UpdateWebToolbarState();
        SyncHubPdfState();
    }

    private void UpdateWebToolbarState()
    {
        if (WebToolbarBorder is null || WebSearchEngineButton is null || WebReaderModeButton is null)
        {
            return;
        }

        WebBackButton.IsEnabled = WebReader.CanGoBack;
        WebForwardButton.IsEnabled = WebReader.CanGoForward;

        if (WebAddressBox.FocusState == FocusState.Unfocused)
        {
            WebAddressBox.Text = WebReader.CurrentExternalUrl ?? string.Empty;
        }

        string engineName = WebNavigationHelper.GetEngineDisplayName(_webSearchEngine);
        WebSearchEngineButton.Content = engineName;
        ToolTipService.SetToolTip(
            WebSearchEngineButton,
            $"当前搜索引擎：{engineName}（点击切换 Bing / Google）");

        bool canUseReaderMode = !WebReader.IsOnStartPage || _isWebReaderModeActive;
        WebReaderModeButton.IsEnabled = canUseReaderMode;
        WebReaderModeButton.Content = _isWebReaderModeActive ? "原网页" : "阅读模式";
        ApplyModeToggleButtonStyle(WebReaderModeButton, _isWebReaderModeActive);
        ToolTipService.SetToolTip(
            WebReaderModeButton,
            _isWebReaderModeActive
                ? "当前处于净化阅读模式（点击切回原网页）"
                : "一键净化正文进入精读排版（恢复单击选词），再点切回原网页");
    }

    private async Task NavigateActiveWebInputAsync(string rawInput)
    {
        string? resolved = WebNavigationHelper.ResolveAddressInput(rawInput, _webSearchEngine);
        if (_isWebReaderModeActive)
        {
            ExitWebReaderMode();
        }

        await WebReader.NavigateToUrlOrStartPageAsync(resolved);
        UpdateWebToolbarState();
    }

    private void ExitWebReaderMode()
    {
        if (!_isWebReaderModeActive) return;
        _isWebReaderModeActive = false;
        ReflowableReader.ClearSelection();
        ReflowableReader.Visibility = Visibility.Collapsed;
        WebReader.Visibility = Visibility.Visible;
        UpdateWebToolbarState();
        SyncHubPdfState();
    }

    private void WebBackButton_Click(object sender, RoutedEventArgs e)
    {
        ExitWebReaderMode();
        WebReader.GoBack();
    }

    private void WebForwardButton_Click(object sender, RoutedEventArgs e)
    {
        ExitWebReaderMode();
        WebReader.GoForward();
    }

    private void WebReloadButton_Click(object sender, RoutedEventArgs e)
    {
        ExitWebReaderMode();
        WebReader.Reload();
    }

    private async void WebAddressBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await NavigateActiveWebInputAsync(WebAddressBox.Text);
        }
    }

    private void WebAddressBox_GotFocus(object sender, RoutedEventArgs e)
    {
        WebAddressBox.SelectAll();
    }

    private void WebSearchEngineButton_Click(object sender, RoutedEventArgs e)
    {
        _webSearchEngine = _webSearchEngine == WebSearchEngineKind.Bing
            ? WebSearchEngineKind.Google
            : WebSearchEngineKind.Bing;
        _settingsService.Update(cfg => cfg.WebSearchEngine = _webSearchEngine);
        WebReader.SetSearchEngine(_webSearchEngine);
        UpdateWebToolbarState();
        ShowReaderToast($"已切换搜索引擎为 {WebNavigationHelper.GetEngineDisplayName(_webSearchEngine)}");
    }

    private async void WebReaderModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isWebReaderModeActive)
        {
            ExitWebReaderMode();
            return;
        }

        if (WebReader.IsOnStartPage)
        {
            WebReader.ShowToast("请先打开一篇英文网页文章后再开启阅读模式");
            return;
        }

        WebReaderModeButton.IsEnabled = false;
        try
        {
            var articleDoc = await WebReader.ExtractArticleForReaderModeAsync();
            if (articleDoc is null)
            {
                WebReader.ShowToast("当前页面暂未识别到可净化正文，可继续在原网页双击查词或拖选");
                return;
            }

            _isWebReaderModeActive = true;
            _loadedReflowableTabId = "__web_reader_mode__:" + (_tabManager.ActiveTabId ?? string.Empty);
            WebReader.ClearSelection(notifyWebView: false);
            WebReader.Visibility = Visibility.Collapsed;
            ReflowableReader.Visibility = Visibility.Visible;

            await ReflowableReader.OpenDocumentAsync(articleDoc, initialChapterIndex: 0, initialScrollRatio: 0.0);
            SyncHubPdfState();
            ReflowableReader.ShowToast("已进入正文净化阅读模式（支持单击选词，点「原网页」可返回）");
        }
        finally
        {
            UpdateWebToolbarState();
        }
    }

    private void ReaderTabScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (ReaderTabScrollViewer.ScrollableWidth <= 0) return;
        int delta = e.GetCurrentPoint(ReaderTabScrollViewer).Properties.MouseWheelDelta;
        double target = Math.Clamp(
            ReaderTabScrollViewer.HorizontalOffset - delta * 0.6,
            0,
            ReaderTabScrollViewer.ScrollableWidth);
        ReaderTabScrollViewer.ChangeView(target, null, null, disableAnimation: false);
        e.Handled = true;
    }

    private void ShowReaderToast(string message)
    {
        if (IsLiveWebReaderActive)
        {
            WebReader.ShowToast(message);
        }
        else if (IsReflowableReaderActive)
        {
            ReflowableReader.ShowToast(message);
        }
        else
        {
            PdfReader.ShowToast(message);
        }
    }

    private async Task ShowDictionaryManagerAsync()
    {
        FloatingHubFlyout.Hide();
        var dialog = new DictionaryManagerDialog(WindowHandle, _settingsService, _dictionaryRepository, _isDarkMode)
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dialog.DictionariesUpdated += updated => DictPane.UpdateDictionaries(updated, refreshCurrentQuery: true);
        _isModalDialogOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _isModalDialogOpen = false;
        }
    }

    private async Task ShowSettingsDialogAsync()
    {
        FloatingHubFlyout.Hide();

        _isModalDialogOpen = true;
        try
        {
            while (true)
            {
                var dialog = new SettingsDialog(_settingsService.Current)
                {
                    XamlRoot = RootGrid.XamlRoot,
                    RequestedTheme = RootGrid.RequestedTheme
                };

                dialog.DarkModeChanged += isDark =>
                {
                    ApplyTheme(isDark, _pdfDarkReadingEnabled, persist: true);
                    dialog.RequestedTheme = RootGrid.RequestedTheme;
                };
                dialog.PdfDarkReadingChanged += enabled =>
                {
                    ApplyTheme(_isDarkMode, enabled, persist: true);
                };
                dialog.LookupGestureChanged += gesture =>
                {
                    PdfReader.LookupGesture = gesture;
                    ReflowableReader.LookupGesture = gesture;
                    _settingsService.Update(s => s.WordLookupGesture = gesture);
                };
                dialog.AutoPronounceChanged += enabled =>
                {
                    ViewModel.AutoPronounceEnabled = enabled;
                    DictPane.SetAutoPronounce(enabled, notify: false);
                    SyncHubDictState();
                    _settingsService.Update(s => s.AutoPronounceEnabled = enabled);
                };
                dialog.GeminiCompactModeChanged += enabled =>
                {
                    ViewModel.GeminiCompactModeEnabled = enabled;
                    GeminiPaneControl.SetCompactMode(enabled, notify: false);
                    SyncHubGeminiState();
                    _settingsService.Update(s => s.GeminiCompactModeEnabled = enabled);
                };
                dialog.ThreePaneModeChanged += enabled =>
                {
                    SetThreePaneMode(enabled, persist: true);
                };
                dialog.SplitRatioPresetSelected += ratio =>
                {
                    ApplySplitPreset(ratio);
                };
                dialog.PdfActionShortcutsChanged += updatedShortcuts =>
                {
                    ApplyPdfActionShortcuts(updatedShortcuts, persist: true);
                };
                dialog.AiPromptsChanged += updatedPrompts =>
                {
                    _settingsService.Update(s => s.AiPrompts = updatedPrompts.Clone());
                };

                await dialog.ShowAsync();

                if (!dialog.OpenUserGuideRequested)
                {
                    break;
                }

                var guideDialog = new UserGuideDialog
                {
                    XamlRoot = RootGrid.XamlRoot,
                    RequestedTheme = RootGrid.RequestedTheme
                };

                var guideResult = await guideDialog.ShowAsync();
                if (guideResult != ContentDialogResult.Secondary)
                {
                    break;
                }
            }
        }
        finally
        {
            _isModalDialogOpen = false;
        }
    }

    private void ApplyPdfActionShortcuts(PdfActionShortcutSettings shortcuts, bool persist)
    {
        var normalized = (shortcuts ?? new PdfActionShortcutSettings()).Clone();
        normalized.Normalize();
        _pdfShortcuts = normalized;

        PdfReader.UpdateActionShortcutHints(_pdfShortcuts);
        ReflowableReader.UpdateActionShortcutHints(_pdfShortcuts);
        WebReader.UpdateActionShortcutHints(_pdfShortcuts);
        DictPane.UpdatePdfActionShortcuts(_pdfShortcuts);
        GeminiPaneControl.UpdatePdfActionShortcuts(_pdfShortcuts);

        if (persist)
        {
            var toSave = _pdfShortcuts.Clone();
            _settingsService.Update(s => s.PdfActionShortcuts = toSave, immediate: true);
        }
    }

    private void TriggerPdfSelectionActionFromShortcut(PdfSelectionAction action)
    {
        if (_isModalDialogOpen || _hubIsOpen) return;
        if (IsLiveWebReaderActive)
        {
            WebReader.TriggerSelectionAction(action);
        }
        else if (IsReflowableReaderActive)
        {
            ReflowableReader.TriggerSelectionAction(action);
        }
        else
        {
            PdfReader.TriggerSelectionAction(action);
        }
    }

    private void ApplySplitPreset(double ratio)
    {
        _splitRatio = Math.Clamp(ratio, 0.25, 0.80);
        ApplyWorkspaceLayout(persist: true, immediatePdfResize: true);
    }

    private void ApplyThreePaneWeightPreset(double pdfWeight, double dictWeight, double geminiWeight)
    {
        var (p, d, g) = WorkspaceLayoutHelper.NormalizeThreePaneWeights(pdfWeight, dictWeight, geminiWeight);
        _threePanePdfWeight = p;
        _threePaneDictWeight = d;
        _threePaneGeminiWeight = g;
        ApplyWorkspaceLayout(persist: true, immediatePdfResize: true);
    }

    private void ToggleFullScreen()
    {
        if (_isFullScreen)
        {
            _appWindow.SetPresenter(AppWindowPresenterKind.Default);
            ApplyBorderlessChrome();
            _isFullScreen = false;
        }
        else
        {
            _appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            _isFullScreen = true;
        }
        SyncHubWindowButtons();
    }

    private void ToggleMaximizeRestore()
    {
        if (_isFullScreen)
        {
            ToggleFullScreen();
            return;
        }

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State == OverlappedPresenterState.Maximized)
            {
                presenter.Restore();
            }
            else
            {
                presenter.Maximize();
            }
            SyncHubWindowButtons();
        }
    }

    private void ShowFloatingHub(PendingHubFocus focus = PendingHubFocus.None)
    {
        _pendingHubFocus = focus;
        UpdateFlyoutPlacementForFabPosition();
        FloatingHubRoot.RequestedTheme = RootGrid.RequestedTheme;
        SyncFloatingHubState();

        if (_hubIsOpen)
        {
            ApplyPendingHubFocus();
            return;
        }

        FlyoutBase.ShowAttachedFlyout(FloatingFab);
    }

    private void ToggleFloatingHub()
    {
        if (_hubIsOpen)
        {
            FloatingHubFlyout.Hide();
        }
        else
        {
            ShowFloatingHub();
        }
    }

    private void UpdateFlyoutPlacementForFabPosition()
    {
        double rootW = RootGrid.ActualWidth;
        double rootH = RootGrid.ActualHeight;
        if (rootW <= 0 || rootH <= 0)
        {
            FloatingHubFlyout.Placement = FlyoutPlacementMode.BottomEdgeAlignedRight;
            return;
        }

        double fabCenterX = Canvas.GetLeft(FloatingFab) + FabSize * 0.5;
        double fabCenterY = Canvas.GetTop(FloatingFab) + FabSize * 0.5;
        bool isRight = fabCenterX >= rootW * 0.5;
        bool isBottom = fabCenterY >= rootH * 0.5;

        FloatingHubFlyout.Placement = (isRight, isBottom) switch
        {
            (true, false) => FlyoutPlacementMode.BottomEdgeAlignedRight,
            (false, false) => FlyoutPlacementMode.BottomEdgeAlignedLeft,
            (true, true) => FlyoutPlacementMode.TopEdgeAlignedRight,
            (false, true) => FlyoutPlacementMode.TopEdgeAlignedLeft
        };
    }

    private void ApplyPendingHubFocus()
    {
        var target = _pendingHubFocus;
        _pendingHubFocus = PendingHubFocus.None;

        if (target == PendingHubFocus.PageJump && PdfReader.HasDocument)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                HubPageNumberInput.Focus(FocusState.Programmatic);
                HubPageNumberInput.SelectAll();
            });
        }
    }

    private void PositionFabFromRelative()
    {
        double rootW = RootGrid.ActualWidth;
        double rootH = RootGrid.ActualHeight;
        if (rootW <= FabSize + FabMarginX * 2 || rootH <= FabSize + FabMarginY * 2) return;

        double maxLeft = rootW - FabSize - FabMarginX;
        double maxTop = rootH - FabSize - FabMarginY;
        double left = FabMarginX + Math.Clamp(_fabRelX, 0.0, 1.0) * (maxLeft - FabMarginX);
        double top = FabMarginY + Math.Clamp(_fabRelY, 0.0, 1.0) * (maxTop - FabMarginY);

        Canvas.SetLeft(FloatingFab, left);
        Canvas.SetTop(FloatingFab, top);
    }

    private void UpdateFabVisualState()
    {
        bool active = _fabHovered || _fabPointerDown || _hubIsOpen;
        FloatingFab.Opacity = active ? 1.0 : 0.80;
        FloatingFab.BorderBrush = active
            ? ThemeHelper.AccentBlueBrush(_isDarkMode)
            : ThemeHelper.CardBorderBrush(_isDarkMode);
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PositionFabFromRelative();
    }

    private async void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isModalDialogOpen) return;

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var altState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu);
        bool altDown = (altState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var shiftState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        bool shiftDown = (shiftState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        if (e.Key == VirtualKey.Escape)
        {
            if (_isDraggingPane || _paneDragPointerDown)
            {
                CancelPaneDrag();
                e.Handled = true;
                return;
            }
            if (_draggingSplitterIndex >= 0)
            {
                CancelSplitterDrag();
                e.Handled = true;
                return;
            }
            if (_hubIsOpen)
            {
                FloatingHubFlyout.Hide();
                e.Handled = true;
                return;
            }
            if (_isFullScreen)
            {
                ToggleFullScreen();
                e.Handled = true;
                return;
            }
            if (_historyWindow is not null)
            {
                CloseLookupHistoryWindow();
                e.Handled = true;
                return;
            }
            if (IsReflowableReaderActive && ReflowableReader.IsTocVisible)
            {
                ReflowableReader.HideTocOverlay();
                e.Handled = true;
                return;
            }
            var focusedPane = ResolvePaneKindForElement(
                RootGrid.XamlRoot is not null
                    ? FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject
                    : null);
            if (focusedPane == WorkspacePaneKind.Dictionary)
            {
                DictPane.ClearSelection();
            }
            else if (focusedPane == WorkspacePaneKind.Gemini)
            {
                GeminiPaneControl.ClearSelection();
            }
            else if (IsLiveWebReaderActive)
            {
                WebReader.ClearSelection();
            }
            else if (IsReflowableReaderActive)
            {
                ReflowableReader.ClearSelection();
            }
            else
            {
                PdfReader.ClearSelection();
            }
            return;
        }

        // User-configurable shortcuts for the floating highlight menu (strictly scoped to current focused pane)
        if (!_hubIsOpen &&
            !IsTextInputFocused() &&
            _pdfShortcuts.TryMatch((int)e.Key, ctrlDown, altDown, shiftDown, out var matchedPdfAction))
        {
            var focusedPane = ResolvePaneKindForElement(
                RootGrid.XamlRoot is not null
                    ? FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject
                    : null);
            bool hasTargetSelection = focusedPane switch
            {
                WorkspacePaneKind.Dictionary => DictPane.HasActiveSelection,
                WorkspacePaneKind.Gemini => GeminiPaneControl.HasActiveSelection,
                _ => HasActiveReadingSelection
            };

            if (hasTargetSelection)
            {
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown)
                {
                    TriggerSelectionActionForPane(focusedPane, matchedPdfAction);
                }
                return;
            }
        }

        if (e.Key == VirtualKey.F11)
        {
            ToggleFullScreen();
            e.Handled = true;
            return;
        }

        if (!ctrlDown) return;

        // Ctrl + , (OEM Comma = 188) toggles the floating control hub
        if ((int)e.Key == 188)
        {
            e.Handled = true;
            ToggleFloatingHub();
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Tab when !altDown:
                if (_tabManager.Count >= 2)
                {
                    e.Handled = true;
                    await CycleTabAsync(shiftDown ? -1 : 1);
                }
                break;
            case VirtualKey.L when !shiftDown && !altDown:
                e.Handled = true;
                FloatingHubFlyout.Hide();
                await FocusOrOpenWebTabAsync();
                break;
            case VirtualKey.W when !shiftDown && !altDown:
                if (_tabManager.ActiveTab is not null)
                {
                    e.Handled = true;
                    await CloseActiveTabAsync();
                }
                break;
            case VirtualKey.D when shiftDown:
                e.Handled = true;
                ApplyTheme(!_isDarkMode, _pdfDarkReadingEnabled, persist: true);
                break;
            case VirtualKey.V when shiftDown:
                e.Handled = true;
                FloatingHubFlyout.Hide();
                await OpenClipboardReadingAsync();
                break;
            case VirtualKey.O:
                e.Handled = true;
                FloatingHubFlyout.Hide();
                await OpenPdfWithPickerAsync();
                break;
            case VirtualKey.G:
                if (IsReflowableReaderActive ? ReflowableReader.HasDocument : PdfReader.HasDocument)
                {
                    e.Handled = true;
                    ShowFloatingHub(PendingHubFocus.PageJump);
                }
                break;
            case VirtualKey.K:
                e.Handled = true;
                FocusDictSearchBox();
                break;
            case VirtualKey.H:
                e.Handled = true;
                ToggleLookupHistoryWindow();
                break;
            case VirtualKey.Number1:
            case VirtualKey.NumberPad1:
                e.Handled = true;
                EnsureToolPaneVisible(0);
                break;
            case VirtualKey.Number2:
            case VirtualKey.NumberPad2:
                e.Handled = true;
                EnsureToolPaneVisible(1);
                break;
            case VirtualKey.Number3:
            case VirtualKey.NumberPad3:
                e.Handled = true;
                SetThreePaneMode(!_isThreePaneMode, persist: true);
                break;
        }
    }

    private void RootGrid_GlobalPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isModalDialogOpen || _hubIsOpen) return;

        var props = e.GetCurrentPoint(RootGrid).Properties;
        int mouseVk = props.IsXButton1Pressed
            ? ShortcutBinding.VkXButton1
            : props.IsXButton2Pressed
                ? ShortcutBinding.VkXButton2
                : 0;
        if (mouseVk == 0) return;

        var targetPane = ResolvePaneKindForElement(e.OriginalSource as DependencyObject);
        bool hasTargetSelection = targetPane switch
        {
            WorkspacePaneKind.Dictionary => DictPane.HasActiveSelection,
            WorkspacePaneKind.Gemini => GeminiPaneControl.HasActiveSelection,
            _ => HasActiveReadingSelection
        };
        if (!hasTargetSelection) return;

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var altState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu);
        bool altDown = (altState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var shiftState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        bool shiftDown = (shiftState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        if (_pdfShortcuts.TryMatch(mouseVk, ctrlDown, altDown, shiftDown, out var matchedAction))
        {
            e.Handled = true;
            TriggerSelectionActionForPane(targetPane, matchedAction);
        }
    }

    private WorkspacePaneKind ResolvePaneKindForElement(DependencyObject? element)
    {
        var current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, DictPaneHost)) return WorkspacePaneKind.Dictionary;
            if (ReferenceEquals(current, GeminiPaneHost)) return WorkspacePaneKind.Gemini;
            if (ReferenceEquals(current, PdfPaneHost)) return WorkspacePaneKind.Pdf;
            current = VisualTreeHelper.GetParent(current);
        }
        return WorkspacePaneKind.Pdf;
    }

    private void TriggerSelectionActionForPane(WorkspacePaneKind pane, PdfSelectionAction action)
    {
        if (_isModalDialogOpen || _hubIsOpen) return;
        switch (pane)
        {
            case WorkspacePaneKind.Dictionary:
                DictPane.TriggerSelectionAction(action);
                break;
            case WorkspacePaneKind.Gemini:
                GeminiPaneControl.TriggerSelectionAction(action);
                break;
            default:
                TriggerPdfSelectionActionFromShortcut(action);
                break;
        }
    }

    private bool IsTextInputFocused()
    {
        if (RootGrid.XamlRoot is null) return false;
        object? focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        return focused is TextBox or PasswordBox or RichEditBox or AutoSuggestBox;
    }

    private static bool IsShiftPressed()
    {
        var state = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        return (state & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
    }

    // ---- Top-Edge Window Drag Strip ----

    private void WindowDragStrip_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        WindowDragHandlePill.Opacity = 0.88;
    }

    private void WindowDragStrip_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_windowDragPending)
        {
            WindowDragHandlePill.Opacity = 0.32;
        }
    }

    private void WindowDragStrip_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(WindowDragStrip).Properties.IsLeftButtonPressed) return;
        _windowDragPending = true;
        _windowDragStartPt = e.GetCurrentPoint(RootGrid).Position;
        WindowDragStrip.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void WindowDragStrip_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_windowDragPending) return;
        var current = e.GetCurrentPoint(RootGrid).Position;
        double dx = current.X - _windowDragStartPt.X;
        double dy = current.Y - _windowDragStartPt.Y;
        if (dx * dx + dy * dy >= DragThresholdPx * DragThresholdPx)
        {
            _windowDragPending = false;
            WindowDragStrip.ReleasePointerCapture(e.Pointer);
            WindowDragHandlePill.Opacity = 0.32;
            ReleaseCapture();
            SendMessage(WindowHandle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
            e.Handled = true;
        }
    }

    private void WindowDragStrip_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_windowDragPending)
        {
            _windowDragPending = false;
            WindowDragStrip.ReleasePointerCapture(e.Pointer);
        }
    }

    private void WindowDragStrip_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _windowDragPending = false;
        WindowDragHandlePill.Opacity = 0.32;
    }

    private void WindowDragStrip_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _windowDragPending = false;
        ToggleMaximizeRestore();
        e.Handled = true;
    }

    // ---- Draggable Floating Settings Button ----

    private void FloatingFab_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _fabHovered = true;
        UpdateFabVisualState();
    }

    private void FloatingFab_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _fabHovered = false;
        UpdateFabVisualState();
    }

    private void FloatingFab_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(FloatingFab).Properties.IsLeftButtonPressed) return;

        _fabPointerDown = true;
        _fabDragged = false;
        _fabDragStartPointer = e.GetCurrentPoint(RootGrid).Position;
        _fabDragStartLeft = Canvas.GetLeft(FloatingFab);
        _fabDragStartTop = Canvas.GetTop(FloatingFab);
        if (double.IsNaN(_fabDragStartLeft)) _fabDragStartLeft = Math.Max(FabMarginX, RootGrid.ActualWidth - FabSize - FabMarginX);
        if (double.IsNaN(_fabDragStartTop)) _fabDragStartTop = FabMarginY;

        FloatingFab.CapturePointer(e.Pointer);
        UpdateFabVisualState();
        e.Handled = true;
    }

    private void FloatingFab_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_fabPointerDown) return;

        var current = e.GetCurrentPoint(RootGrid).Position;
        double dx = current.X - _fabDragStartPointer.X;
        double dy = current.Y - _fabDragStartPointer.Y;

        if (!_fabDragged && (dx * dx + dy * dy) >= DragThresholdPx * DragThresholdPx)
        {
            _fabDragged = true;
            if (_hubIsOpen)
            {
                FloatingHubFlyout.Hide();
            }
        }

        if (_fabDragged)
        {
            double maxLeft = Math.Max(FabMarginX, RootGrid.ActualWidth - FabSize - FabMarginX);
            double maxTop = Math.Max(FabMarginY, RootGrid.ActualHeight - FabSize - FabMarginY);
            double nextLeft = Math.Clamp(_fabDragStartLeft + dx, FabMarginX, maxLeft);
            double nextTop = Math.Clamp(_fabDragStartTop + dy, FabMarginY, maxTop);

            Canvas.SetLeft(FloatingFab, nextLeft);
            Canvas.SetTop(FloatingFab, nextTop);
            e.Handled = true;
        }
    }

    private void FloatingFab_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_fabPointerDown) return;
        bool wasDragged = _fabDragged;
        _fabPointerDown = false;
        _fabDragged = false;
        FloatingFab.ReleasePointerCapture(e.Pointer);
        UpdateFabVisualState();

        if (wasDragged)
        {
            PersistFabRelativePosition();
        }
        else
        {
            ToggleFloatingHub();
        }
        e.Handled = true;
    }

    private void FloatingFab_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_fabPointerDown) return;
        bool wasDragged = _fabDragged;
        _fabPointerDown = false;
        _fabDragged = false;
        UpdateFabVisualState();
        if (wasDragged)
        {
            PersistFabRelativePosition();
        }
    }

    private void PersistFabRelativePosition()
    {
        double spanX = RootGrid.ActualWidth - FabSize - FabMarginX * 2;
        double spanY = RootGrid.ActualHeight - FabSize - FabMarginY * 2;
        if (spanX > 1 && spanY > 1)
        {
            _fabRelX = Math.Clamp((Canvas.GetLeft(FloatingFab) - FabMarginX) / spanX, 0.0, 1.0);
            _fabRelY = Math.Clamp((Canvas.GetTop(FloatingFab) - FabMarginY) / spanY, 0.0, 1.0);
            _settingsService.Update(s =>
            {
                s.FloatingButtonRelX = _fabRelX;
                s.FloatingButtonRelY = _fabRelY;
            });
        }
    }

    // ---- Floating Hub Flyout Lifecycle & Actions ----

    private void FloatingHubFlyout_Opening(object? sender, object e)
    {
        FloatingHubRoot.RequestedTheme = RootGrid.RequestedTheme;
        SyncFloatingHubState();
    }

    private void FloatingHubFlyout_Opened(object? sender, object e)
    {
        _hubIsOpen = true;
        UpdateFabVisualState();
        ApplyPendingHubFocus();
    }

    private void FloatingHubFlyout_Closed(object? sender, object e)
    {
        _hubIsOpen = false;
        _pendingHubFocus = PendingHubFocus.None;
        UpdateFabVisualState();
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
        => ApplyTheme(!_isDarkMode, _pdfDarkReadingEnabled, persist: true);

    private void HubFullScreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();
    private void HubMinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        FloatingHubFlyout.Hide();
        if (_appWindow.Presenter is OverlappedPresenter p) p.Minimize();
    }
    private void HubMaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximizeRestore();
    private void HubCloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void DictTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isThreePaneMode)
        {
            ViewModel.ActiveRightTab = 0;
            SetThreePaneMode(false, persist: true);
        }
        else
        {
            SwitchRightTab(0);
        }
    }

    private void GeminiTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isThreePaneMode)
        {
            ViewModel.ActiveRightTab = 1;
            SetThreePaneMode(false, persist: true);
        }
        else
        {
            SwitchRightTab(1);
        }
    }

    private void HubThreePaneToggleButton_Click(object sender, RoutedEventArgs e)
        => SetThreePaneMode(!_isThreePaneMode, persist: true);

    private async void OpenDictManager_Click(object sender, RoutedEventArgs e) => await ShowDictionaryManagerAsync();
    private async void OpenSettings_Click(object sender, RoutedEventArgs e) => await ShowSettingsDialogAsync();

    // Reading Hub Actions
    private async void HubOpenPdfButton_Click(object sender, RoutedEventArgs e)
    {
        FloatingHubFlyout.Hide();
        await OpenPdfWithPickerAsync();
    }

    private async void HubClipboardReadButton_Click(object sender, RoutedEventArgs e)
    {
        FloatingHubFlyout.Hide();
        await OpenClipboardReadingAsync();
    }

    private async void HubWebReadButton_Click(object sender, RoutedEventArgs e)
    {
        FloatingHubFlyout.Hide();
        await FocusOrOpenWebTabAsync();
    }

    private void HubPdfDarkModeButton_Click(object sender, RoutedEventArgs e) => PdfReader.ToggleDarkMode();

    private void HubPrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsReflowableReaderActive) ReflowableReader.PreviousChapter();
        else PdfReader.PreviousPage();
    }

    private void HubNextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsReflowableReaderActive) ReflowableReader.NextChapter();
        else PdfReader.NextPage();
    }

    private void HubPdfZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsReflowableReaderActive) ReflowableReader.AdjustZoom(-10);
        else PdfReader.AdjustZoom(-0.15);
    }

    private void HubPdfZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsReflowableReaderActive) ReflowableReader.AdjustZoom(10);
        else PdfReader.AdjustZoom(0.15);
    }

    private void HubPdfZoomResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsReflowableReaderActive) ReflowableReader.SetZoomPercent(100);
        else PdfReader.SetZoomFactor(1.0);
    }

    private void HubPageNumberInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitHubPageJump();
            e.Handled = true;
        }
    }

    private void HubPageNumberInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (IsReflowableReaderActive)
        {
            HubPageNumberInput.Text = (ReflowableReader.CurrentChapterIndex + 1).ToString();
        }
        else if (PdfReader.HasDocument)
        {
            HubPageNumberInput.Text = (PdfReader.CurrentPageIndex + 1).ToString();
        }
    }

    private void CommitHubPageJump()
    {
        if (IsReflowableReaderActive)
        {
            if (int.TryParse(HubPageNumberInput.Text.Trim(), out int oneBasedChap) && ReflowableReader.ChapterCount > 0)
            {
                ReflowableReader.NavigateToChapter(Math.Clamp(oneBasedChap - 1, 0, ReflowableReader.ChapterCount - 1));
            }
            else
            {
                HubPageNumberInput.Text = (ReflowableReader.CurrentChapterIndex + 1).ToString();
            }
            return;
        }

        if (int.TryParse(HubPageNumberInput.Text.Trim(), out int oneBased) && PdfReader.HasDocument)
        {
            PdfReader.ScrollToPage(Math.Clamp(oneBased - 1, 0, PdfReader.PageCount - 1));
        }
        else if (PdfReader.HasDocument)
        {
            HubPageNumberInput.Text = (PdfReader.CurrentPageIndex + 1).ToString();
        }
    }

    // Dictionary Top Search Bar Actions
    private void FocusDictSearchBox()
    {
        FloatingHubFlyout.Hide();
        EnsureToolPaneVisible(0);
        DispatcherQueue.TryEnqueue(() =>
        {
            DictSearchBox.Focus(FocusState.Programmatic);
            DictSearchBox.SelectAll();
        });
    }

    private void DictSearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        DictSearchBox.SelectAll();
    }

    private void DictSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = LookupFromDictSearchBarAsync();
        }
    }

    private void DictSearchButton_Click(object sender, RoutedEventArgs e) => _ = LookupFromDictSearchBarAsync();

    private async Task LookupFromDictSearchBarAsync()
    {
        string text = DictSearchBox.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        EnsureToolPaneVisible(0);
        await DictPane.LookupWordAsync(text, source: LookupSource.Manual, sourceLabel: "手动搜索");
    }

    private void DictHeaderHistoryButton_Click(object sender, RoutedEventArgs e)
        => ToggleLookupHistoryWindow();

    private void HubDictHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        FloatingHubFlyout.Hide();
        OpenLookupHistoryWindow();
    }

    private void ToggleLookupHistoryWindow()
    {
        if (_historyWindow is not null)
        {
            CloseLookupHistoryWindow();
        }
        else
        {
            OpenLookupHistoryWindow();
        }
    }

    private RectInt32? GetPdfPaneScreenRectPx()
    {
        try
        {
            if (PdfPaneHost.ActualWidth <= 0 || PdfPaneHost.ActualHeight <= 0)
            {
                return null;
            }

            var origin = new Win32Point { X = 0, Y = 0 };
            if (!ClientToScreen(WindowHandle, ref origin))
            {
                return null;
            }

            double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
            var ptInRoot = PdfPaneHost.TransformToVisual(RootGrid).TransformPoint(new Point(0, 0));
            return new RectInt32(
                origin.X + (int)Math.Round(ptInRoot.X * scale),
                origin.Y + (int)Math.Round(ptInRoot.Y * scale),
                (int)Math.Round(PdfPaneHost.ActualWidth * scale),
                (int)Math.Round(PdfPaneHost.ActualHeight * scale));
        }
        catch
        {
            return null;
        }
    }

    private void OpenLookupHistoryWindow()
    {
        if (_historyWindow is not null)
        {
            _historyWindow.Activate();
            return;
        }

        var cfg = _settingsService.Current;
        RectInt32? savedBounds = (cfg.HistoryWindowLeft.HasValue && cfg.HistoryWindowTop.HasValue)
            ? new RectInt32(
                (int)Math.Round(cfg.HistoryWindowLeft.Value),
                (int)Math.Round(cfg.HistoryWindowTop.Value),
                cfg.HistoryWindowWidth.HasValue ? (int)Math.Round(cfg.HistoryWindowWidth.Value) : 0,
                cfg.HistoryWindowHeight.HasValue ? (int)Math.Round(cfg.HistoryWindowHeight.Value) : 0)
            : null;

        var pdfAnchor = GetPdfPaneScreenRectPx();
        var win = new LookupHistoryWindow(_lookupHistoryStore, _appWindow.Id, _isDarkMode, savedBounds, pdfAnchor);
        win.WordLookupRequested += word =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                EnsureToolPaneVisible(0);
                await DictPane.LookupWordAsync(word, source: LookupSource.Dictionary, recordHistory: false);
            });
        };
        win.BoundsChanged += rect =>
        {
            _settingsService.Update(s =>
            {
                s.HistoryWindowLeft = rect.X;
                s.HistoryWindowTop = rect.Y;
                s.HistoryWindowWidth = rect.Width;
                s.HistoryWindowHeight = rect.Height;
            });
        };
        win.PdfPageJumpHandler = JumpToPdfPageFromHistory;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_historyWindow, win))
            {
                _historyWindow = null;
                UpdateHistoryButtonStyle();
            }
        };

        _historyWindow = win;
        UpdateHistoryButtonStyle();
        win.Activate();
    }

    private void CloseLookupHistoryWindow()
    {
        var win = _historyWindow;
        _historyWindow = null;
        UpdateHistoryButtonStyle();
        win?.Close();
    }

    private void LookupHistoryStore_Changed()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateHistorySummaryIndicators(_lookupHistoryStore.GetSummary());
        });
    }

    private void UpdateHistoryButtonStyle()
    {
        if (DictHeaderHistoryButton is not null)
        {
            ApplyModeToggleButtonStyle(DictHeaderHistoryButton, _historyWindow is not null);
        }
    }

    private void UpdateHistorySummaryIndicators(LookupHistorySummary summary)
    {
        string label = summary.UniqueWordCount > 0 ? $"历史 ({summary.UniqueWordCount})" : "历史";
        DictHeaderHistoryText.Text = label;
        HubDictHistoryButton.Content = label;
    }

    private (bool Success, string? Message) JumpToPdfPageFromHistory(int oneBasedPage)
    {
        if (!PdfReader.HasDocument)
        {
            return (false, "当前未打开 PDF 文档");
        }
        if (oneBasedPage < 1 || oneBasedPage > PdfReader.PageCount)
        {
            return (false, $"当前 PDF 共 {PdfReader.PageCount} 页，无法跳转到第 {oneBasedPage} 页");
        }

        PdfReader.ScrollToPage(oneBasedPage - 1);
        return (true, null);
    }

    private void HubAutoPronounceButton_Click(object sender, RoutedEventArgs e)
        => DictPane.SetAutoPronounce(!DictPane.AutoPronounceEnabled, notify: true);

    private void HubDictZoomOutButton_Click(object sender, RoutedEventArgs e)
        => DictPane.AdjustZoom(IsShiftPressed() ? -5 : -1);
    private void HubDictZoomInButton_Click(object sender, RoutedEventArgs e)
        => DictPane.AdjustZoom(IsShiftPressed() ? 5 : 1);
    private void HubDictZoomResetButton_Click(object sender, RoutedEventArgs e)
        => DictPane.SetZoomPercent(100);

    // Gemini Hub Actions
    private void HubGeminiCompactButton_Click(object sender, RoutedEventArgs e)
        => GeminiPaneControl.SetCompactMode(!GeminiPaneControl.CompactModeEnabled, notify: true);
    private void HubGeminiExpandInputButton_Click(object sender, RoutedEventArgs e)
        => GeminiPaneControl.ToggleInputExpanded();
    private void HubGeminiResendButton_Click(object sender, RoutedEventArgs e)
    {
        GeminiPaneControl.ResendLastPrompt();
        FloatingHubFlyout.Hide();
    }
    private void HubGeminiNewChatButton_Click(object sender, RoutedEventArgs e)
    {
        GeminiPaneControl.OpenNewChat();
        FloatingHubFlyout.Hide();
    }
    private void HubGeminiReloadButton_Click(object sender, RoutedEventArgs e)
    {
        GeminiPaneControl.Reload();
        FloatingHubFlyout.Hide();
    }
    private void HubGeminiZoomOutButton_Click(object sender, RoutedEventArgs e)
        => GeminiPaneControl.AdjustZoom(IsShiftPressed() ? -5 : -1);
    private void HubGeminiZoomInButton_Click(object sender, RoutedEventArgs e)
        => GeminiPaneControl.AdjustZoom(IsShiftPressed() ? 5 : 1);
    private void HubGeminiZoomResetButton_Click(object sender, RoutedEventArgs e)
        => GeminiPaneControl.SetZoomPercent(100);

    // Split Presets (2-pane and 3-pane)
    private void HubSplit50_Click(object sender, RoutedEventArgs e) => ApplySplitPreset(0.50);
    private void HubSplit56_Click(object sender, RoutedEventArgs e) => ApplySplitPreset(0.56);
    private void HubSplit65_Click(object sender, RoutedEventArgs e) => ApplySplitPreset(0.65);
    private void HubSplit70_Click(object sender, RoutedEventArgs e) => ApplySplitPreset(0.70);

    private void HubThreePaneEqual_Click(object sender, RoutedEventArgs e)
        => ApplyThreePaneWeightPreset(1.0 / 3.0, 1.0 / 3.0, 1.0 / 3.0);

    private void HubThreePaneBalanced_Click(object sender, RoutedEventArgs e)
        => ApplyThreePaneWeightPreset(
            WorkspaceLayoutHelper.DefaultThreePanePdfWeight,
            WorkspaceLayoutHelper.DefaultThreePaneDictWeight,
            WorkspaceLayoutHelper.DefaultThreePaneGeminiWeight);

    private void HubThreePaneWidePdf_Click(object sender, RoutedEventArgs e)
        => ApplyThreePaneWeightPreset(0.50, 0.25, 0.25);

    private void HubThreePaneResetOrder_Click(object sender, RoutedEventArgs e)
    {
        _paneOrder = new List<WorkspacePaneKind>(WorkspaceLayoutHelper.DefaultPaneOrder);
        _threePanePdfWeight = WorkspaceLayoutHelper.DefaultThreePanePdfWeight;
        _threePaneDictWeight = WorkspaceLayoutHelper.DefaultThreePaneDictWeight;
        _threePaneGeminiWeight = WorkspaceLayoutHelper.DefaultThreePaneGeminiWeight;
        ApplyWorkspaceLayout(persist: true, immediatePdfResize: true);
    }

    // ---- Window Lifecycle, Dual-Splitter Dragging & Pane Drag-to-Reorder ----

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_isInitialized) return;
        if (!args.DidPositionChange && !args.DidSizeChange && !args.DidPresenterChange) return;

        bool isMaximized = sender.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Maximized;
        SyncHubWindowButtons();

        _settingsService.Update(s =>
        {
            s.IsMaximized = isMaximized;
            if (!isMaximized && !_isFullScreen)
            {
                var size = sender.Size;
                var pos = sender.Position;
                if (size.Width >= 720 && size.Height >= 500)
                {
                    s.WindowWidth = size.Width;
                    s.WindowHeight = size.Height;
                    s.WindowLeft = pos.X;
                    s.WindowTop = pos.Y;
                }
            }
        });
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        CaptureActiveTabPosition();
        PersistTabsToSettings(immediate: true);
        _lookupHistoryStore.Changed -= LookupHistoryStore_Changed;
        CloseLookupHistoryWindow();
        ReflowableReader.CloseCurrentDocument();
        PdfReader.DisposeDocument();
    }

    // ---- Dual Splitter Dragging ----

    private (int Index, Border Bar, Border Grip) ResolveSplitter(object sender)
    {
        if (ReferenceEquals(sender, SplitterBar2))
        {
            return (1, SplitterBar2, SplitterGrip2);
        }
        return (0, SplitterBar1, SplitterGrip1);
    }

    private void SplitterBar_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingSplitterIndex >= 0) return;
        var (_, bar, grip) = ResolveSplitter(sender);
        bar.Background = ThemeHelper.SplitterHoverBgBrush(_isDarkMode);
        grip.Background = ThemeHelper.SplitterGripHoverBrush(_isDarkMode);
    }

    private void SplitterBar_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingSplitterIndex >= 0) return;
        var (_, bar, grip) = ResolveSplitter(sender);
        ApplySplitterIdleColors(bar, grip);
    }

    private void SplitterBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var (index, bar, grip) = ResolveSplitter(sender);
        if (!e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed) return;

        if (!_isThreePaneMode)
        {
            double totalAvailable = SplitGrid.ActualWidth - Splitter1Column.ActualWidth;
            if (totalAvailable <= MinTwoPaneWidth * 2) return;

            _draggingSplitterIndex = 0;
            _activeSplitterBar = bar;
            _activeSplitterGrip = grip;
            _dragStartWindowX = e.GetCurrentPoint(SplitGrid).Position.X;
            _dragStartSlot0Width = Slot0Column.ActualWidth;

            double slot0Ratio = Math.Clamp(_dragStartSlot0Width / totalAvailable, 0.20, 0.80);
            _pendingSplitRatio = _isPdfOnRightInTwoPane ? Math.Clamp(1.0 - slot0Ratio, 0.25, 0.80) : Math.Clamp(slot0Ratio, 0.25, 0.80);

            bar.CapturePointer(e.Pointer);
            bar.Background = ThemeHelper.AccentBlueBrush(_isDarkMode);
            grip.Background = new SolidColorBrush(Colors.White);

            SplitterOverlayCanvas.Visibility = Visibility.Visible;
            int leftPct = (int)Math.Round(slot0Ratio * 100);
            UpdateSplitterPreviewVisual(_dragStartSlot0Width, $"{leftPct}% / {100 - leftPct}%");
            e.Handled = true;
            return;
        }

        // Three-pane mode
        double totalThreeAvailable = SplitGrid.ActualWidth - Splitter1Column.ActualWidth - Splitter2Column.ActualWidth;
        if (totalThreeAvailable <= MinThreePaneWidth * 3) return;

        _draggingSplitterIndex = index;
        _activeSplitterBar = bar;
        _activeSplitterGrip = grip;
        _dragStartWindowX = e.GetCurrentPoint(SplitGrid).Position.X;
        _dragStartSlot0Width = Slot0Column.ActualWidth;
        _dragStartSlot1Width = Slot1Column.ActualWidth;
        _dragStartSlot2Width = Slot2Column.ActualWidth;

        _pendingSlot0Weight = _dragStartSlot0Width / totalThreeAvailable;
        _pendingSlot1Weight = _dragStartSlot1Width / totalThreeAvailable;
        _pendingSlot2Weight = _dragStartSlot2Width / totalThreeAvailable;

        bar.CapturePointer(e.Pointer);
        bar.Background = ThemeHelper.AccentBlueBrush(_isDarkMode);
        grip.Background = new SolidColorBrush(Colors.White);

        SplitterOverlayCanvas.Visibility = Visibility.Visible;
        double initialLineOffset = index == 0
            ? _dragStartSlot0Width
            : _dragStartSlot0Width + Splitter1Column.ActualWidth + _dragStartSlot1Width;
        UpdateSplitterPreviewVisual(initialLineOffset, FormatThreePanePercentPill(_pendingSlot0Weight, _pendingSlot1Weight, _pendingSlot2Weight));
        e.Handled = true;
    }

    private void SplitterBar_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingSplitterIndex < 0) return;

        double currentX = e.GetCurrentPoint(SplitGrid).Position.X;
        double deltaX = currentX - _dragStartWindowX;

        if (!_isThreePaneMode)
        {
            double totalAvailable = SplitGrid.ActualWidth - Splitter1Column.ActualWidth;
            if (totalAvailable <= MinTwoPaneWidth * 2) return;

            double minSlot0 = _isPdfOnRightInTwoPane
                ? Math.Max(MinTwoPaneWidth, totalAvailable * 0.20)
                : Math.Max(MinTwoPaneWidth, totalAvailable * 0.25);
            double maxSlot0 = _isPdfOnRightInTwoPane
                ? Math.Min(totalAvailable - MinTwoPaneWidth, totalAvailable * 0.75)
                : Math.Min(totalAvailable - MinTwoPaneWidth, totalAvailable * 0.80);

            double desiredSlot0 = Math.Clamp(_dragStartSlot0Width + deltaX, minSlot0, Math.Max(minSlot0, maxSlot0));
            double slot0Ratio = desiredSlot0 / totalAvailable;
            _pendingSplitRatio = _isPdfOnRightInTwoPane
                ? Math.Clamp(1.0 - slot0Ratio, 0.25, 0.80)
                : Math.Clamp(slot0Ratio, 0.25, 0.80);

            int leftPct = (int)Math.Round(slot0Ratio * 100);
            UpdateSplitterPreviewVisual(desiredSlot0, $"{leftPct}% / {100 - leftPct}%");
            e.Handled = true;
            return;
        }

        // Three-pane mode
        double totalThreeAvailable = SplitGrid.ActualWidth - Splitter1Column.ActualWidth - Splitter2Column.ActualWidth;
        if (totalThreeAvailable <= MinThreePaneWidth * 3) return;

        double minPanePx = Math.Max(MinThreePaneWidth, totalThreeAvailable * WorkspaceLayoutHelper.MinPaneWeight);

        if (_draggingSplitterIndex == 0)
        {
            double combined = _dragStartSlot0Width + _dragStartSlot1Width;
            double newSlot0 = Math.Clamp(_dragStartSlot0Width + deltaX, minPanePx, Math.Max(minPanePx, combined - minPanePx));
            double newSlot1 = combined - newSlot0;

            _pendingSlot0Weight = newSlot0 / totalThreeAvailable;
            _pendingSlot1Weight = newSlot1 / totalThreeAvailable;
            _pendingSlot2Weight = Math.Max(WorkspaceLayoutHelper.MinPaneWeight, 1.0 - _pendingSlot0Weight - _pendingSlot1Weight);

            UpdateSplitterPreviewVisual(newSlot0, FormatThreePanePercentPill(_pendingSlot0Weight, _pendingSlot1Weight, _pendingSlot2Weight));
        }
        else
        {
            double combined = _dragStartSlot1Width + _dragStartSlot2Width;
            double newSlot1 = Math.Clamp(_dragStartSlot1Width + deltaX, minPanePx, Math.Max(minPanePx, combined - minPanePx));
            double newSlot2 = combined - newSlot1;

            _pendingSlot0Weight = _dragStartSlot0Width / totalThreeAvailable;
            _pendingSlot1Weight = newSlot1 / totalThreeAvailable;
            _pendingSlot2Weight = newSlot2 / totalThreeAvailable;

            double lineOffset = _dragStartSlot0Width + Splitter1Column.ActualWidth + newSlot1;
            UpdateSplitterPreviewVisual(lineOffset, FormatThreePanePercentPill(_pendingSlot0Weight, _pendingSlot1Weight, _pendingSlot2Weight));
        }

        e.Handled = true;
    }

    private static string FormatThreePanePercentPill(double w0, double w1, double w2)
    {
        int p0 = (int)Math.Round(w0 * 100);
        int p1 = (int)Math.Round(w1 * 100);
        int p2 = Math.Max(1, 100 - p0 - p1);
        return $"{p0}% / {p1}% / {p2}%";
    }

    private void UpdateSplitterPreviewVisual(double leftOffsetPx, string pillText)
    {
        double splitterW = SplitterThickness;
        double lineX = leftOffsetPx + (splitterW - SplitterPreviewLine.Width) * 0.5;
        SplitterPreviewLine.Height = Math.Max(0, SplitGrid.ActualHeight);
        Canvas.SetLeft(SplitterPreviewLine, lineX);
        Canvas.SetTop(SplitterPreviewLine, 0);

        SplitterRatioPillText.Text = pillText;

        double pillW = SplitterRatioPill.ActualWidth > 0 ? SplitterRatioPill.ActualWidth : 96;
        double pillX = Math.Clamp(lineX - pillW * 0.5, 8, Math.Max(8, SplitGrid.ActualWidth - pillW - 8));
        double pillY = Math.Max(16, SplitGrid.ActualHeight * 0.5 - 14);
        Canvas.SetLeft(SplitterRatioPill, pillX);
        Canvas.SetTop(SplitterRatioPill, pillY);
    }

    private void SplitterBar_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingSplitterIndex < 0) return;
        FinishSplitterDrag(e.Pointer, commit: true);
        e.Handled = true;
    }

    private void SplitterBar_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingSplitterIndex >= 0)
        {
            FinishSplitterDrag(null, commit: true);
        }
    }

    private void CancelSplitterDrag()
    {
        if (_draggingSplitterIndex >= 0)
        {
            FinishSplitterDrag(null, commit: false);
        }
    }

    private void FinishSplitterDrag(Pointer? pointer, bool commit)
    {
        int finishedIndex = _draggingSplitterIndex;
        var bar = _activeSplitterBar;
        var grip = _activeSplitterGrip;

        _draggingSplitterIndex = -1;
        _activeSplitterBar = null;
        _activeSplitterGrip = null;

        if (pointer is not null && bar is not null)
        {
            bar.ReleasePointerCapture(pointer);
        }

        SplitterOverlayCanvas.Visibility = Visibility.Collapsed;
        if (bar is not null && grip is not null)
        {
            ApplySplitterIdleColors(bar, grip);
        }

        if (!commit || finishedIndex < 0) return;

        if (!_isThreePaneMode)
        {
            ApplySplitPreset(_pendingSplitRatio);
        }
        else
        {
            SetThreePaneWeight(_paneOrder[0], _pendingSlot0Weight);
            SetThreePaneWeight(_paneOrder[1], _pendingSlot1Weight);
            SetThreePaneWeight(_paneOrder[2], _pendingSlot2Weight);
            NormalizeLocalThreePaneWeights();
            ApplyWorkspaceLayout(persist: true, immediatePdfResize: true);
        }
    }

    private void SplitterBar_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_isThreePaneMode)
        {
            ApplyThreePaneWeightPreset(
                WorkspaceLayoutHelper.DefaultThreePanePdfWeight,
                WorkspaceLayoutHelper.DefaultThreePaneDictWeight,
                WorkspaceLayoutHelper.DefaultThreePaneGeminiWeight);
        }
        else
        {
            ApplySplitPreset(DefaultSplitRatio);
        }
        e.Handled = true;
    }

    // ---- Pane Header Drag-to-Reorder ----

    private static bool IsInsideButton(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is ButtonBase) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static WorkspacePaneKind ParsePaneTag(object? tag) => tag?.ToString() switch
    {
        "Dictionary" => WorkspacePaneKind.Dictionary,
        "Gemini" => WorkspacePaneKind.Gemini,
        _ => WorkspacePaneKind.Pdf
    };

    private string GetPaneDisplayName(WorkspacePaneKind pane, bool isThreePane)
    {
        string aiName = AiProviderCatalog.Get(ViewModel.SelectedAiProvider).DisplayName;
        if (!isThreePane && pane != WorkspacePaneKind.Pdf)
        {
            return $"词典 / {aiName}";
        }

        return pane switch
        {
            WorkspacePaneKind.Pdf => "PDF 阅读",
            WorkspacePaneKind.Dictionary => "离线词典",
            WorkspacePaneKind.Gemini => aiName,
            _ => "窗口"
        };
    }

    private void PaneHeader_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Grid header) return;
        if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;

        _paneDragPointerDown = true;
        _isDraggingPane = false;
        _draggingHeader = header;
        _draggingPane = ParsePaneTag(header.Tag);
        _paneDragStartPt = e.GetCurrentPoint(SplitGrid).Position;

        if (_isThreePaneMode)
        {
            _dragSourceSlot = Math.Max(0, _paneOrder.IndexOf(_draggingPane));
            double x0 = 0;
            double w0 = Slot0Column.ActualWidth;
            double x1 = w0 + Splitter1Column.ActualWidth;
            double w1 = Slot1Column.ActualWidth;
            double x2 = x1 + w1 + Splitter2Column.ActualWidth;
            double w2 = Slot2Column.ActualWidth;
            _dragSlotRects = [(x0, w0), (x1, w1), (x2, w2)];
        }
        else
        {
            bool draggingPdf = _draggingPane == WorkspacePaneKind.Pdf;
            _dragSourceSlot = draggingPdf
                ? (_isPdfOnRightInTwoPane ? 1 : 0)
                : (_isPdfOnRightInTwoPane ? 0 : 1);
            double x0 = 0;
            double w0 = Slot0Column.ActualWidth;
            double x1 = w0 + Splitter1Column.ActualWidth;
            double w1 = Slot1Column.ActualWidth;
            _dragSlotRects = [(x0, w0), (x1, w1)];
        }

        _dragTargetSlot = _dragSourceSlot;
        header.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void PaneHeader_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_paneDragPointerDown || _draggingHeader is null) return;

        var pt = e.GetCurrentPoint(SplitGrid).Position;
        if (!_isDraggingPane)
        {
            double dx = pt.X - _paneDragStartPt.X;
            double dy = pt.Y - _paneDragStartPt.Y;
            if (dx * dx + dy * dy < PaneDragThresholdPx * PaneDragThresholdPx)
            {
                return;
            }

            _isDraggingPane = true;
            if (_hubIsOpen)
            {
                FloatingHubFlyout.Hide();
            }
            PaneDragOverlayCanvas.Visibility = Visibility.Visible;
        }

        UpdatePaneDragVisual(pt);
        e.Handled = true;
    }

    private void UpdatePaneDragVisual(Point pointerInSplitGrid)
    {
        if (_dragSlotRects.Length < 2) return;

        double totalH = Math.Max(0, SplitGrid.ActualHeight);
        double totalW = Math.Max(0, SplitGrid.ActualWidth);

        // Determine target slot from pointer X
        int targetSlot;
        if (_dragSlotRects.Length == 3)
        {
            double split01 = _dragSlotRects[0].Left + _dragSlotRects[0].Width + SplitterThickness * 0.5;
            double split12 = _dragSlotRects[1].Left + _dragSlotRects[1].Width + SplitterThickness * 0.5;
            targetSlot = pointerInSplitGrid.X < split01
                ? 0
                : pointerInSplitGrid.X < split12 ? 1 : 2;
        }
        else
        {
            double split01 = _dragSlotRects[0].Left + _dragSlotRects[0].Width + SplitterThickness * 0.5;
            targetSlot = pointerInSplitGrid.X < split01 ? 0 : 1;
        }

        _dragTargetSlot = targetSlot;

        // 1. Dim source pane slot
        var src = _dragSlotRects[_dragSourceSlot];
        DragSourceDimRect.Width = Math.Max(0, src.Width);
        DragSourceDimRect.Height = totalH;
        Canvas.SetLeft(DragSourceDimRect, src.Left);
        Canvas.SetTop(DragSourceDimRect, 0);

        // 2. Highlight target drop slot & insertion bar
        if (targetSlot != _dragSourceSlot)
        {
            var dst = _dragSlotRects[targetSlot];
            DragTargetSlotHighlight.Visibility = Visibility.Visible;
            DragTargetSlotHighlight.Width = Math.Max(0, dst.Width - 8);
            DragTargetSlotHighlight.Height = Math.Max(0, totalH - 8);
            Canvas.SetLeft(DragTargetSlotHighlight, dst.Left + 4);
            Canvas.SetTop(DragTargetSlotHighlight, 4);

            DragInsertionBar.Visibility = Visibility.Visible;
            DragInsertionBar.Height = Math.Max(0, totalH - 16);
            double barX = targetSlot < _dragSourceSlot
                ? dst.Left + 2
                : dst.Left + dst.Width - DragInsertionBar.Width - 2;
            Canvas.SetLeft(DragInsertionBar, barX);
            Canvas.SetTop(DragInsertionBar, 8);
        }
        else
        {
            DragTargetSlotHighlight.Visibility = Visibility.Collapsed;
            DragInsertionBar.Visibility = Visibility.Collapsed;
        }

        // 3. Position floating ghost card following pointer
        DragGhostTitleText.Text = GetPaneDisplayName(_draggingPane, _isThreePaneMode);
        if (targetSlot == _dragSourceSlot)
        {
            DragGhostActionText.Text = "左右拖动以调整位置";
        }
        else if (_isThreePaneMode)
        {
            DragGhostActionText.Text = targetSlot switch
            {
                0 => "→ 移至最左",
                1 => "→ 移至中间",
                _ => "→ 移至最右"
            };
        }
        else
        {
            DragGhostActionText.Text = targetSlot == 0 ? "→ 移至左侧" : "→ 移至右侧";
        }

        double cardW = DragGhostCard.ActualWidth > 0 ? DragGhostCard.ActualWidth : 190;
        double cardX = Math.Clamp(pointerInSplitGrid.X - cardW * 0.5, 8, Math.Max(8, totalW - cardW - 8));
        double cardY = Math.Clamp(pointerInSplitGrid.Y - 18, 8, Math.Max(8, totalH - 48));
        Canvas.SetLeft(DragGhostCard, cardX);
        Canvas.SetTop(DragGhostCard, cardY);
    }

    private void PaneHeader_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_paneDragPointerDown) return;
        FinishPaneDrag(e.Pointer, commit: true);
        e.Handled = true;
    }

    private void PaneHeader_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_paneDragPointerDown)
        {
            FinishPaneDrag(null, commit: false);
        }
    }

    private void CancelPaneDrag()
    {
        if (_paneDragPointerDown || _isDraggingPane)
        {
            FinishPaneDrag(null, commit: false);
        }
    }

    private void FinishPaneDrag(Pointer? pointer, bool commit)
    {
        bool wasDragging = _isDraggingPane;
        int sourceSlot = _dragSourceSlot;
        int targetSlot = _dragTargetSlot;
        var header = _draggingHeader;

        _paneDragPointerDown = false;
        _isDraggingPane = false;
        _draggingHeader = null;
        _dragSlotRects = Array.Empty<(double, double)>();

        if (pointer is not null && header is not null)
        {
            header.ReleasePointerCapture(pointer);
        }

        PaneDragOverlayCanvas.Visibility = Visibility.Collapsed;

        if (!commit || !wasDragging || sourceSlot == targetSlot) return;

        if (_isThreePaneMode)
        {
            _paneOrder = WorkspaceLayoutHelper.ReorderPane(_paneOrder, sourceSlot, targetSlot);
        }
        else
        {
            _isPdfOnRightInTwoPane = !_isPdfOnRightInTwoPane;
        }

        ApplyWorkspaceLayout(persist: true, immediatePdfResize: true);
    }
}
