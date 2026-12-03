using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using EreadWindows.Core.Ai;
using EreadWindows.Core.Documents;
using EreadWindows.Core.Models;
using EreadWindows.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace EreadWindows.Controls;

public sealed partial class ReflowableReaderPane : UserControl
{
    private sealed record ActiveSelectionState(
        string SelectedText,
        string ContextText,
        bool IsWord,
        Rect AnchorRectDip);

    private LocalDictServer? _localServer;
    private LoadedReflowableDocument? _document;
    private int _currentChapterIndex;
    private double _currentScrollRatio;
    private double? _pendingRestoreScrollRatio;
    private bool _webViewReady;
    private bool _webViewInitFailed;
    private bool _isDarkMode;
    private int _zoomPercent = 100;
    private PdfActionShortcutSettings _pdfShortcuts = new();
    private ActiveSelectionState? _activeSelection;
    private (int ChapterIndex, string Word, long TickMs) _lastWordLookupDispatch = (-1, string.Empty, 0);
    private CancellationTokenSource? _toastCts;

    public WordLookupGesture LookupGesture { get; set; } = WordLookupGesture.SingleClickSelectDoubleClickLookup;
    public bool AutoShowSelectionMenu { get; private set; } = true;
    public bool HasDocument => _document is not null;
    public bool HasActiveSelection => _activeSelection is not null;
    public LoadedReflowableDocument? CurrentDocument => _document;
    public int CurrentChapterIndex => _currentChapterIndex;
    public double CurrentScrollRatio => _currentScrollRatio;
    public int ChapterCount => _document?.Chapters.Count ?? 0;
    public int ZoomPercent => _zoomPercent;
    public bool IsTocVisible => TocOverlay.Visibility == Visibility.Visible;

    public event Action<string, int, string>? DictLookupRequested;
    public event Action<string>? LiteralTranslateRequested;
    public event Action<string>? WhyTranslateRequested;
    public event Action<string, string>? ContextTranslateRequested;
    public event Action<string, string>? WordDeepAnalysisRequested;
    public event Action<string>? ReadAloudRequested;
    public event Action<int>? ChapterChanged;
    public event Action<double>? ScrollRatioChanged;
    public event Action<int>? ZoomPercentChanged;
    public event Action<string>? FileDropped;
    public event Action<PdfSelectionAction>? SelectionActionShortcutTriggered;
    public event Action<int, bool, bool>? HostShortcutTriggered;

    public ReflowableReaderPane()
    {
        InitializeComponent();
        TocDrawer.Translation = new Vector3(0, 0, 28);
        ViewportGrid.SizeChanged += (_, _) => RepositionActionCard();
    }

    public void AttachServer(LocalDictServer localServer, int initialZoomPercent)
    {
        _localServer = localServer;
        _zoomPercent = Math.Clamp(initialZoomPercent, 60, 220);
    }

    public async Task OpenDocumentAsync(
        LoadedReflowableDocument document,
        int initialChapterIndex = 0,
        double initialScrollRatio = 0.0)
    {
        CloseCurrentDocument();

        _document = document;
        _localServer?.SetActiveReaderDocument(document);

        int safeChapter = document.Chapters.Count > 0
            ? Math.Clamp(initialChapterIndex, 0, document.Chapters.Count - 1)
            : 0;
        _currentChapterIndex = safeChapter;
        _currentScrollRatio = Math.Clamp(initialScrollRatio, 0.0, 1.0);
        _pendingRestoreScrollRatio = _currentScrollRatio > 0.01 ? _currentScrollRatio : null;

        TocOverlay.Visibility = Visibility.Collapsed;
        BuildTocList();

        await EnsureWebViewInitializedAsync();
        NavigateToChapterInternal(safeChapter, anchor: null, preservePendingScroll: true);
        ChapterChanged?.Invoke(_currentChapterIndex);
    }

    public void CloseCurrentDocument()
    {
        ClearSelection(notifyWebView: false);
        TocOverlay.Visibility = Visibility.Collapsed;
        _localServer?.SetActiveReaderDocument(null);
        _document?.Dispose();
        _document = null;
        _currentChapterIndex = 0;
        _currentScrollRatio = 0;
        _pendingRestoreScrollRatio = null;
    }

    public void SetDarkMode(bool isDark)
    {
        _isDarkMode = isDark;
        UpdateWebViewBackgroundColor();
        _ = ApplyThemeToWebViewAsync();
    }

    public void SetAutoShowSelectionMenu(bool enabled, bool showFeedback = false)
    {
        AutoShowSelectionMenu = enabled;

        if (!enabled)
        {
            SelectionActionCard.Visibility = Visibility.Collapsed;
        }
        else if (_activeSelection is not null)
        {
            ShowSelectionActionCard(_activeSelection);
        }

        if (showFeedback)
        {
            ShowToast(enabled
                ? "已开启划词自动弹出二级菜单"
                : "已关闭划词自动弹出（快捷键仍生效，右键可临时呼出）");
        }
    }

    public void UpdateActionShortcutHints(PdfActionShortcutSettings shortcuts)
    {
        _pdfShortcuts = shortcuts.Clone();
        SelectionActionCard.UpdateShortcutTooltips(shortcuts);
        _ = ApplyShortcutsToWebViewAsync();
    }

    public void SetZoomPercent(int percent, bool notify = true)
    {
        int clamped = Math.Clamp(percent, 60, 220);
        if (clamped == _zoomPercent) return;
        _zoomPercent = clamped;
        _ = ApplyZoomToWebViewAsync();
        if (notify)
        {
            ZoomPercentChanged?.Invoke(_zoomPercent);
        }
    }

    public void AdjustZoom(int deltaPercent) => SetZoomPercent(_zoomPercent + deltaPercent);

    public void NavigateToChapter(int chapterIndex, string? anchor = null)
    {
        if (_document is null || _document.Chapters.Count == 0) return;
        int safe = Math.Clamp(chapterIndex, 0, _document.Chapters.Count - 1);
        _pendingRestoreScrollRatio = null;
        _currentScrollRatio = 0;

        if (safe == _currentChapterIndex && !string.IsNullOrWhiteSpace(anchor))
        {
            _ = ScrollToAnchorAsync(anchor);
            TocOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        _currentChapterIndex = safe;
        TocOverlay.Visibility = Visibility.Collapsed;
        NavigateToChapterInternal(safe, anchor, preservePendingScroll: false);
        BuildTocList();
        ChapterChanged?.Invoke(_currentChapterIndex);
    }

    public void PreviousChapter()
    {
        if (_document is null || _currentChapterIndex <= 0) return;
        NavigateToChapter(_currentChapterIndex - 1);
    }

    public void NextChapter()
    {
        if (_document is null || _currentChapterIndex >= _document.Chapters.Count - 1) return;
        NavigateToChapter(_currentChapterIndex + 1);
    }

    public void ToggleTocOverlay()
    {
        if (_document is null || !_document.HasToc) return;
        bool willShow = TocOverlay.Visibility != Visibility.Visible;
        if (willShow)
        {
            BuildTocList();
        }
        TocOverlay.Visibility = willShow ? Visibility.Visible : Visibility.Collapsed;
    }

    public void HideTocOverlay() => TocOverlay.Visibility = Visibility.Collapsed;

    public void ClearSelection(bool notifyWebView = true)
    {
        _activeSelection = null;
        SelectionActionCard.Visibility = Visibility.Collapsed;
        if (notifyWebView && _webViewReady && ReaderWebView.CoreWebView2 is not null)
        {
            _ = ReaderWebView.CoreWebView2.ExecuteScriptAsync("window.__ereadClearSelection && window.__ereadClearSelection();");
        }
    }

    public bool TriggerSelectionAction(PdfSelectionAction action)
    {
        if (_activeSelection is null) return false;

        switch (action)
        {
            case PdfSelectionAction.DictLookup:
                TriggerDictLookup();
                return true;
            case PdfSelectionAction.LiteralTranslate:
                TriggerLiteralTranslate();
                return true;
            case PdfSelectionAction.WhyTranslate:
                TriggerWhyTranslate();
                return true;
            case PdfSelectionAction.ContextTranslate:
                TriggerContextTranslate();
                return true;
            case PdfSelectionAction.AiWordDeep:
                TriggerAiWordDeep();
                return true;
            case PdfSelectionAction.ReadAloud:
                TriggerReadAloud();
                return true;
            case PdfSelectionAction.Copy:
                TriggerCopy();
                return true;
            default:
                return false;
        }
    }

    public void ShowToast(string message)
    {
        ToastBannerText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;

        _toastCts?.Cancel();
        _toastCts?.Dispose();
        var cts = new CancellationTokenSource();
        _toastCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2200, cts.Token);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!cts.Token.IsCancellationRequested)
                    {
                        ToastBanner.Visibility = Visibility.Collapsed;
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private async Task EnsureWebViewInitializedAsync()
    {
        if (_webViewReady || _webViewInitFailed) return;

        try
        {
            var env = await App.CurrentApp.GetSharedWebView2EnvironmentAsync();
            await ReaderWebView.EnsureCoreWebView2Async(env);

            var core = ReaderWebView.CoreWebView2;
            core.Settings.IsScriptEnabled = true;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Profile.PreferredColorScheme = _isDarkMode
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
            UpdateWebViewBackgroundColor();

            core.NavigationCompleted += Core_NavigationCompleted;
            core.WebMessageReceived += Core_WebMessageReceived;
            core.NewWindowRequested += Core_NewWindowRequested;

            _webViewReady = true;
        }
        catch (Exception ex)
        {
            _webViewInitFailed = true;
            ShowToast($"文档阅读器初始化失败：{ex.Message}");
        }
    }

    private void NavigateToChapterInternal(int chapterIndex, string? anchor, bool preservePendingScroll)
    {
        ClearSelection(notifyWebView: false);
        if (!preservePendingScroll)
        {
            _pendingRestoreScrollRatio = null;
        }

        if (!_webViewReady || ReaderWebView.CoreWebView2 is null || _document is null || _localServer is null || !_localServer.IsRunning)
        {
            return;
        }

        string darkParam = _isDarkMode ? "1" : "0";
        string url = $"{_localServer.BaseUrl}/reader/doc/{Uri.EscapeDataString(_document.DocumentId)}/chapter/{chapterIndex}?dark={darkParam}&zoom={_zoomPercent}";
        if (!string.IsNullOrWhiteSpace(anchor))
        {
            url += $"&anchor={Uri.EscapeDataString(anchor)}";
        }

        ReaderWebView.CoreWebView2.Navigate(url);
    }

    private async void Core_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        await ApplyThemeToWebViewAsync();
        await ApplyZoomToWebViewAsync();
        await ApplyShortcutsToWebViewAsync();

        if (_pendingRestoreScrollRatio.HasValue)
        {
            double ratio = _pendingRestoreScrollRatio.Value;
            _pendingRestoreScrollRatio = null;
            try
            {
                string r = ratio.ToString("0.####", CultureInfo.InvariantCulture);
                await sender.ExecuteScriptAsync($"window.__ereadScrollToRatio && window.__ereadScrollToRatio({r});");
            }
            catch
            {
            }
        }
    }

    private void Core_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (!string.IsNullOrWhiteSpace(args.Uri) &&
            (args.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             args.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = args.Uri,
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }
    }

    private void Core_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            string? type = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(type)) return;

            switch (type)
            {
                case "selection":
                {
                    string text = root.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty;
                    string context = root.TryGetProperty("context", out var cProp) ? cProp.GetString() ?? string.Empty : string.Empty;
                    bool isWord = root.TryGetProperty("isWord", out var wProp) && wProp.GetBoolean();
                    bool clickedSameWord = root.TryGetProperty("clickedSameWord", out var sProp) && sProp.GetBoolean();
                    bool forceShowMenu = root.TryGetProperty("forceShowMenu", out var fProp) && fProp.GetBoolean();
                    Rect rect = ReadRect(root);

                    if (string.IsNullOrWhiteSpace(text))
                    {
                        DispatcherQueue.TryEnqueue(() => ClearSelection(notifyWebView: false));
                        return;
                    }

                    var selection = new ActiveSelectionState(text.Trim(), context.Trim(), isWord, rect);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _activeSelection = selection;
                        if (AutoShowSelectionMenu || forceShowMenu)
                        {
                            ShowSelectionActionCard(selection);
                        }
                        else
                        {
                            SelectionActionCard.Visibility = Visibility.Collapsed;
                        }

                        if (isWord && clickedSameWord)
                        {
                            DispatchWordLookup(selection);
                        }
                    });
                    break;
                }

                case "wordDoubleClick":
                {
                    string text = root.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty;
                    string context = root.TryGetProperty("context", out var cProp) ? cProp.GetString() ?? string.Empty : string.Empty;
                    Rect rect = ReadRect(root);
                    if (string.IsNullOrWhiteSpace(text)) return;

                    var selection = new ActiveSelectionState(text.Trim(), context.Trim(), true, rect);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _activeSelection = selection;
                        if (AutoShowSelectionMenu)
                        {
                            ShowSelectionActionCard(selection);
                        }
                        else
                        {
                            SelectionActionCard.Visibility = Visibility.Collapsed;
                        }

                        if (LookupGesture == WordLookupGesture.SingleClickSelectDoubleClickLookup)
                        {
                            DispatchWordLookup(selection);
                        }
                    });
                    break;
                }

                case "rightClick":
                {
                    Rect rect = ReadRect(root);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_activeSelection is null) return;
                        _activeSelection = _activeSelection with { AnchorRectDip = rect };
                        ShowSelectionActionCard(_activeSelection);
                    });
                    break;
                }

                case "selectionRect":
                {
                    Rect rect = ReadRect(root);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_activeSelection is null) return;
                        _activeSelection = _activeSelection with { AnchorRectDip = rect };
                        RepositionActionCard();
                    });
                    break;
                }

                case "clearSelection":
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _activeSelection = null;
                        SelectionActionCard.Visibility = Visibility.Collapsed;
                    });
                    break;
                }

                case "scroll":
                {
                    if (root.TryGetProperty("scrollRatio", out var rProp) && rProp.TryGetDouble(out double ratio))
                    {
                        _currentScrollRatio = Math.Clamp(ratio, 0.0, 1.0);
                        DispatcherQueue.TryEnqueue(() => ScrollRatioChanged?.Invoke(_currentScrollRatio));
                    }
                    break;
                }

                case "zoom":
                {
                    if (root.TryGetProperty("delta", out var dProp) && dProp.TryGetInt32(out int delta))
                    {
                        DispatcherQueue.TryEnqueue(() => AdjustZoom(delta > 0 ? 10 : -10));
                    }
                    break;
                }

                case "navigateChapter":
                {
                    if (root.TryGetProperty("chapterIndex", out var idxProp) && idxProp.TryGetInt32(out int idx))
                    {
                        DispatcherQueue.TryEnqueue(() => NavigateToChapter(idx));
                    }
                    break;
                }

                case "navigateHref":
                {
                    string? href = root.TryGetProperty("href", out var hProp) ? hProp.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(href) && _document is not null)
                    {
                        string baseDir = _currentChapterIndex >= 0 && _currentChapterIndex < _document.Chapters.Count
                            ? _document.Chapters[_currentChapterIndex].BaseAssetDir
                            : string.Empty;
                        var resolved = _document.ResolveHref(href, baseDir);
                        if (resolved.HasValue)
                        {
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                int targetChapter = resolved.Value.ChapterIndex < 0
                                    ? _currentChapterIndex
                                    : resolved.Value.ChapterIndex;
                                NavigateToChapter(targetChapter, resolved.Value.Anchor);
                            });
                        }
                    }
                    break;
                }

                case "pdfActionShortcut":
                {
                    if (root.TryGetProperty("action", out var actProp) &&
                        actProp.TryGetInt32(out int actInt) &&
                        Enum.IsDefined(typeof(PdfSelectionAction), actInt))
                    {
                        var action = (PdfSelectionAction)actInt;
                        DispatcherQueue.TryEnqueue(() => SelectionActionShortcutTriggered?.Invoke(action));
                    }
                    break;
                }

                case "hostShortcut":
                {
                    if (root.TryGetProperty("vk", out var vkProp) && vkProp.TryGetInt32(out int vk))
                    {
                        bool ctrl = root.TryGetProperty("ctrl", out var cProp) && cProp.GetBoolean();
                        bool shift = root.TryGetProperty("shift", out var sProp) && sProp.GetBoolean();
                        DispatcherQueue.TryEnqueue(() => HostShortcutTriggered?.Invoke(vk, ctrl, shift));
                    }
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ReflowableReaderPane] WebMessage parse error: {ex.Message}");
        }
    }

    private static Rect ReadRect(JsonElement root)
    {
        if (root.TryGetProperty("rect", out var rProp) && rProp.ValueKind == JsonValueKind.Object)
        {
            double left = rProp.TryGetProperty("left", out var l) ? l.GetDouble() : 120;
            double top = rProp.TryGetProperty("top", out var t) ? t.GetDouble() : 120;
            double right = rProp.TryGetProperty("right", out var r) ? r.GetDouble() : left + 60;
            double bottom = rProp.TryGetProperty("bottom", out var b) ? b.GetDouble() : top + 24;
            return new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        }
        return new Rect(120, 120, 60, 24);
    }

    private void ShowSelectionActionCard(ActiveSelectionState selection)
    {
        SelectionActionCard.Prepare(selection.SelectedText, selection.IsWord, ViewportGrid.ActualWidth);
        SelectionActionCard.Visibility = Visibility.Visible;
        SelectionActionCard.UpdateLayout();
        RepositionActionCard();
    }

    private void RepositionActionCard()
    {
        if (_activeSelection is null || SelectionActionCard.Visibility != Visibility.Visible)
        {
            return;
        }

        double vpW = ViewportGrid.ActualWidth;
        double vpH = ViewportGrid.ActualHeight;
        if (vpW <= 0 || vpH <= 0) return;

        SelectionActionCard.UpdateResponsiveLayout(vpW);
        SelectionActionCard.UpdateLayout();
        double cardW = SelectionActionCard.ActualWidth > 0 ? SelectionActionCard.ActualWidth : 360;
        double cardH = SelectionActionCard.ActualHeight > 0 ? SelectionActionCard.ActualHeight : 78;

        var anchor = _activeSelection.AnchorRectDip;
        double centerX = anchor.Left + anchor.Width * 0.5;
        double left = Math.Clamp(centerX - cardW * 0.5, 10, Math.Max(10, vpW - cardW - 10));

        double belowTop = anchor.Bottom + 10;
        double aboveTop = anchor.Top - cardH - 10;
        double top = belowTop + cardH <= vpH - 10
            ? belowTop
            : aboveTop >= 10
                ? aboveTop
                : Math.Clamp(belowTop, 10, Math.Max(10, vpH - cardH - 10));

        Canvas.SetLeft(SelectionActionCard, left);
        Canvas.SetTop(SelectionActionCard, top);
    }

    private void BuildTocList()
    {
        TocItemsPanel.Children.Clear();
        if (_document is null) return;

        TocBookSubtitleText.Text = string.IsNullOrWhiteSpace(_document.Author)
            ? _document.Title
            : $"{_document.Title} · {_document.Author}";

        foreach (var item in _document.TocItems)
        {
            var captured = item;
            bool isCurrent = captured.ChapterIndex == _currentChapterIndex && string.IsNullOrEmpty(captured.Anchor);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10 + captured.Depth * 14, 6, 10, 6),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(isCurrent ? 1 : 0),
                Content = new TextBlock
                {
                    Text = captured.Title,
                    FontSize = captured.Depth == 0 ? 12.5 : 12,
                    FontWeight = isCurrent
                        ? Microsoft.UI.Text.FontWeights.SemiBold
                        : Microsoft.UI.Text.FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };

            if (isCurrent)
            {
                btn.Background = ThemeHelper.AccentSoftBgBrush(_isDarkMode);
                btn.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
                btn.BorderBrush = ThemeHelper.AccentBlueBrush(_isDarkMode);
            }
            else
            {
                btn.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }

            btn.Click += (_, _) => NavigateToChapter(captured.ChapterIndex, captured.Anchor);
            TocItemsPanel.Children.Add(btn);
        }
    }

    private void DispatchWordLookup(ActiveSelectionState selection, bool allowRapidRepeat = false)
    {
        string word = GeminiPromptBuilder.CleanTappedWord(selection.SelectedText);
        if (string.IsNullOrWhiteSpace(word)) return;

        long nowMs = Environment.TickCount64;
        if (!allowRapidRepeat &&
            _lastWordLookupDispatch.ChapterIndex == _currentChapterIndex &&
            string.Equals(_lastWordLookupDispatch.Word, word, StringComparison.OrdinalIgnoreCase) &&
            nowMs - _lastWordLookupDispatch.TickMs < 450)
        {
            return;
        }

        _lastWordLookupDispatch = (_currentChapterIndex, word, nowMs);
        DictLookupRequested?.Invoke(word, _currentChapterIndex + 1, selection.ContextText);
    }

    private void UpdateWebViewBackgroundColor()
    {
        try
        {
            ReaderWebView.DefaultBackgroundColor = _isDarkMode
                ? Windows.UI.Color.FromArgb(255, 20, 25, 35)
                : Windows.UI.Color.FromArgb(255, 250, 249, 246);
        }
        catch
        {
        }
    }

    private async Task ApplyThemeToWebViewAsync()
    {
        if (!_webViewReady || ReaderWebView.CoreWebView2 is null) return;
        try
        {
            ReaderWebView.CoreWebView2.Profile.PreferredColorScheme = _isDarkMode
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
            await ReaderWebView.CoreWebView2.ExecuteScriptAsync(
                $"window.__ereadSetTheme && window.__ereadSetTheme({(_isDarkMode ? "true" : "false")});");
        }
        catch
        {
        }
    }

    private async Task ApplyZoomToWebViewAsync()
    {
        if (!_webViewReady || ReaderWebView.CoreWebView2 is null) return;
        try
        {
            await ReaderWebView.CoreWebView2.ExecuteScriptAsync(
                $"window.__ereadSetZoom && window.__ereadSetZoom({_zoomPercent});");
        }
        catch
        {
        }
    }

    private async Task ScrollToAnchorAsync(string anchor)
    {
        if (!_webViewReady || ReaderWebView.CoreWebView2 is null) return;
        try
        {
            string encoded = JsonSerializer.Serialize(anchor);
            await ReaderWebView.CoreWebView2.ExecuteScriptAsync(
                $"window.__ereadScrollToAnchor && window.__ereadScrollToAnchor({encoded});");
        }
        catch
        {
        }
    }

    private async Task ApplyShortcutsToWebViewAsync()
    {
        if (!_webViewReady || ReaderWebView.CoreWebView2 is null) return;
        try
        {
            var items = new List<object>();
            foreach (var action in PdfActionShortcutSettings.OrderedActions)
            {
                var b = _pdfShortcuts.GetBinding(action);
                if (!b.IsBound) continue;
                items.Add(new
                {
                    vk = b.VirtualKeyCode,
                    ctrl = b.Ctrl,
                    alt = b.Alt,
                    shift = b.Shift,
                    action = (int)action
                });
            }
            string json = JsonSerializer.Serialize(items);
            await ReaderWebView.CoreWebView2.ExecuteScriptAsync(
                $"window.__ereadUpdateShortcuts && window.__ereadUpdateShortcuts({json});");
        }
        catch
        {
        }
    }

    private void CardDictLookup_Click() => TriggerDictLookup();
    private void CardLiteralTranslate_Click() => TriggerLiteralTranslate();
    private void CardWhyTranslate_Click() => TriggerWhyTranslate();
    private void CardContextTranslate_Click() => TriggerContextTranslate();
    private void CardAiWordDeep_Click() => TriggerAiWordDeep();
    private void CardReadAloud_Click() => TriggerReadAloud();
    private void CardCopy_Click() => TriggerCopy();
    private void DismissSelectionButton_Click() => ClearSelection();
    private void CloseTocButton_Click(object sender, RoutedEventArgs e) => HideTocOverlay();
    private void TocBackdrop_Tapped(object sender, TappedRoutedEventArgs e) => HideTocOverlay();

    private void TriggerDictLookup()
    {
        if (_activeSelection is null) return;
        DispatchWordLookup(_activeSelection, allowRapidRepeat: true);
    }

    private void TriggerLiteralTranslate()
    {
        if (_activeSelection is null) return;
        LiteralTranslateRequested?.Invoke(_activeSelection.SelectedText);
    }

    private void TriggerWhyTranslate()
    {
        if (_activeSelection is null) return;
        WhyTranslateRequested?.Invoke(_activeSelection.SelectedText);
    }

    private void TriggerContextTranslate()
    {
        if (_activeSelection is null) return;
        ContextTranslateRequested?.Invoke(_activeSelection.SelectedText, _activeSelection.ContextText);
    }

    private void TriggerAiWordDeep()
    {
        if (_activeSelection is null) return;
        WordDeepAnalysisRequested?.Invoke(_activeSelection.SelectedText, _activeSelection.ContextText);
    }

    private void TriggerReadAloud()
    {
        if (_activeSelection is null) return;
        ReadAloudRequested?.Invoke(_activeSelection.SelectedText);
    }

    private void TriggerCopy()
    {
        if (_activeSelection is null) return;
        var pkg = new DataPackage();
        pkg.SetText(_activeSelection.SelectedText);
        Clipboard.SetContent(pkg);
        ShowToast("已复制到剪贴板");
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "打开阅读文档";
            e.DragUIOverride.IsCaptionVisible = true;
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();
        var supportedFile = items
            .OfType<StorageFile>()
            .FirstOrDefault(f => SupportedReadingFormats.IsSupportedFile(f.Path));

        if (supportedFile is not null)
        {
            FileDropped?.Invoke(supportedFile.Path);
        }
    }
}

