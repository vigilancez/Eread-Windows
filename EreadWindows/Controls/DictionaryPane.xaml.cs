using System.Globalization;
using System.Numerics;
using System.Text.Json;
using EreadWindows.Core.Dict;
using EreadWindows.Core.Models;
using EreadWindows.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace EreadWindows.Controls;

public sealed partial class DictionaryPane : UserControl
{
    private const string ExtractAudioLinksJs = """
        (function() {
          var visible = [];
          var hidden = [];
          var seen = Object.create(null);
          function addUrl(url, isVis) {
            if (!url || seen[url]) return;
            seen[url] = true;
            if (isVis) visible.push(url); else hidden.push(url);
          }
          function isVisibleEl(el) {
            if (!el) return false;
            var style = window.getComputedStyle(el);
            if (!style || style.display === 'none' || style.visibility === 'hidden' || style.opacity === '0') {
              return false;
            }
            return el.getClientRects().length > 0;
          }
          var anchors = document.querySelectorAll('a[href]');
          for (var i = 0; i < anchors.length; i++) {
            var a = anchors[i];
            var href = (a.getAttribute('href') || '').trim();
            if (/^sound:\/\//i.test(href)) {
              addUrl(href, isVisibleEl(a));
            }
          }
          var mediaEls = document.querySelectorAll('audio[src], audio source[src]');
          for (var j = 0; j < mediaEls.length; j++) {
            var src = (mediaEls[j].getAttribute('src') || '').trim();
            if (src) addUrl(src, true);
          }
          return visible.concat(hidden);
        })()
        """;

    private sealed record ActiveSelectionState(
        string SelectedText,
        string ContextText,
        bool IsWord,
        Rect AnchorRectDip);

    private DictionaryRepository? _repository;
    private LocalDictServer? _localServer;
    private LookupHistoryStore? _historyStore;
    private bool _webViewReady;
    private bool _webViewInitFailed;
    private int _zoomPercent = 100;
    private bool _autoPronounceEnabled = true;
    private bool _isDarkMode;

    private long _lookupVersion;
    private long _lastAutoPronouncedVersion = -1;
    private string? _lastNavigatedWord;
    private IReadOnlyList<LoadedDictionaryInfo> _dictionaries = Array.Empty<LoadedDictionaryInfo>();
    private PdfActionShortcutSettings _pdfShortcuts = new();
    private ActiveSelectionState? _activeSelection;
    private CancellationTokenSource? _toastCts;

    public event Action? ManageDictionariesRequested;
    public event Action<bool>? AutoPronounceChanged;
    public event Action<int>? ZoomPercentChanged;
    public event Action<string>? QueryChanged;
    public event Action<string>? LiteralTranslateRequested;
    public event Action<string>? WhyTranslateRequested;
    public event Action<string, string>? ContextTranslateRequested;
    public event Action<string, string>? WordDeepAnalysisRequested;
    public event Action<string>? ReadAloudRequested;

    public int ZoomPercent => _zoomPercent;
    public bool AutoPronounceEnabled => _autoPronounceEnabled;
    public bool AutoShowSelectionMenu { get; private set; } = true;
    public bool HasActiveSelection => _activeSelection is not null;
    public string? LastQuery => _lastNavigatedWord;

    public DictionaryPane()
    {
        InitializeComponent();
        ViewportGrid.SizeChanged += (_, _) => RepositionActionCard();
    }

    public void AttachServices(
        DictionaryRepository repository,
        LocalDictServer localServer,
        LookupHistoryStore historyStore,
        bool autoPronounceEnabled,
        int zoomPercent)
    {
        _repository = repository;
        _localServer = localServer;
        _historyStore = historyStore;
        _autoPronounceEnabled = autoPronounceEnabled;
        _zoomPercent = Math.Clamp(zoomPercent, 50, 150);

        _ = EnsureWebViewInitializedAsync();
    }

    public void SetAutoPronounce(bool enabled, bool notify = false)
    {
        _autoPronounceEnabled = enabled;
        if (notify)
        {
            AutoPronounceChanged?.Invoke(_autoPronounceEnabled);
        }
    }

    public void SetDarkMode(bool isDark)
    {
        _isDarkMode = isDark;
        UpdateSuggestionChipsTheme();
        UpdateWebViewBackgroundColor();
        _ = ApplyThemeToWebViewAsync();
    }

    public void SetAutoShowSelectionMenu(bool enabled)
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
    }

    public void UpdatePdfActionShortcuts(PdfActionShortcutSettings shortcuts)
    {
        _pdfShortcuts = shortcuts.Clone();
        SelectionActionCard.UpdateShortcutTooltips(shortcuts);
        _ = ApplyShortcutsToWebViewAsync();
    }

    public void ClearSelection(bool notifyWebView = true)
    {
        _activeSelection = null;
        SelectionActionCard.Visibility = Visibility.Collapsed;
        if (notifyWebView && _webViewReady && DictWebView.CoreWebView2 is not null)
        {
            _ = DictWebView.CoreWebView2.ExecuteScriptAsync("window.__ereadClearSelection && window.__ereadClearSelection();");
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

    public void SetZoomPercent(int percent, bool notify = true)
    {
        int clamped = Math.Clamp(percent, 50, 150);
        if (clamped == _zoomPercent) return;
        _zoomPercent = clamped;
        _ = ApplyZoomToWebViewAsync();
        if (notify)
        {
            ZoomPercentChanged?.Invoke(_zoomPercent);
        }
    }

    public void AdjustZoom(int delta) => SetZoomPercent(_zoomPercent + delta);

    public void UpdateDictionaries(IReadOnlyList<LoadedDictionaryInfo> dictionaries, bool refreshCurrentQuery = false)
    {
        _dictionaries = dictionaries;
        int enabledCount = dictionaries.Count(d => d.Enabled);
        ReadyDictCountText.Text = $"已就绪 {enabledCount} 本离线 MDX 词典";

        if (dictionaries.Count == 0)
        {
            DictWebView.Visibility = Visibility.Collapsed;
            NotFoundPanel.Visibility = Visibility.Collapsed;
            ReadyPlaceholderPanel.Visibility = Visibility.Collapsed;
            EmptyDictsPanel.Visibility = Visibility.Visible;
        }
        else if (string.IsNullOrWhiteSpace(_lastNavigatedWord))
        {
            EmptyDictsPanel.Visibility = Visibility.Collapsed;
            DictWebView.Visibility = Visibility.Collapsed;
            NotFoundPanel.Visibility = Visibility.Collapsed;
            ReadyPlaceholderPanel.Visibility = Visibility.Visible;
        }
        else if (refreshCurrentQuery)
        {
            _ = LookupWordAsync(
                _lastNavigatedWord,
                forceReload: true,
                suppressAutoPronounce: true,
                source: LookupSource.Dictionary,
                pdfPageNumber: null,
                recordHistory: false);
        }
    }

    public void SetBusy(bool isBusy, string? message = null)
    {
        BusyOverlay.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(message))
        {
            BusyStatusText.Text = message;
        }
    }

    public async Task LookupWordAsync(
        string rawWord,
        bool forceReload = false,
        bool suppressAutoPronounce = false,
        LookupSource source = LookupSource.Dictionary,
        int? pdfPageNumber = null,
        bool recordHistory = true,
        string? context = null,
        string? sourceLabel = null)
    {
        string cleaned = HtmlResourceRewriter.CleanSelectedLookupText(rawWord);
        if (string.IsNullOrWhiteSpace(cleaned)) return;

        QueryChanged?.Invoke(cleaned);
        if (_repository is null || _localServer is null) return;

        if (_dictionaries.Count == 0)
        {
            UpdateDictionaries(_repository.GetLoadedDictionaries());
            if (_dictionaries.Count == 0)
            {
                return;
            }
        }

        ClearSelection(notifyWebView: false);
        long version = Interlocked.Increment(ref _lookupVersion);
        if (suppressAutoPronounce)
        {
            _lastAutoPronouncedVersion = version;
        }
        SetBusy(true, $"正在查询「{cleaned}」…");

        try
        {
            var result = await _repository.LookupAsync(cleaned, _isDarkMode);
            if (version != _lookupVersion) return;

            if (result.Hits.Count == 0)
            {
                _lastNavigatedWord = cleaned;
                ShowNotFoundWithSuggestions(result);
                return;
            }

            if (recordHistory && !forceReload)
            {
                string? effectiveSourceLabel = !string.IsNullOrWhiteSpace(sourceLabel)
                    ? sourceLabel
                    : source == LookupSource.Dictionary
                        ? "离线词典"
                        : null;
                _historyStore?.RecordLookupResult(result, source, pdfPageNumber, context, effectiveSourceLabel);
            }

            await EnsureWebViewInitializedAsync();
            if (_webViewInitFailed || DictWebView.CoreWebView2 is null) return;

            EmptyDictsPanel.Visibility = Visibility.Collapsed;
            ReadyPlaceholderPanel.Visibility = Visibility.Collapsed;
            NotFoundPanel.Visibility = Visibility.Collapsed;
            DictWebView.Visibility = Visibility.Visible;

            bool sameWordRequery = !forceReload &&
                string.Equals(_lastNavigatedWord, cleaned, StringComparison.OrdinalIgnoreCase);
            _lastNavigatedWord = cleaned;

            if (sameWordRequery && _webViewReady)
            {
                // Re-queried same word: trigger auto-pronounce directly without reloading page
                if (!suppressAutoPronounce && _autoPronounceEnabled && TryConsumeAutoPronounce(version))
                {
                    await TriggerAutoPronounceFromDomAsync(version, allowRetry: false);
                }
            }
            else
            {
                string darkParam = _isDarkMode ? "1" : "0";
                string lookupUrl = $"{_localServer.BaseUrl}/dict/lookup?q={Uri.EscapeDataString(cleaned)}&dark={darkParam}&v={version}";
                DictWebView.CoreWebView2.Navigate(lookupUrl);
            }
        }
        finally
        {
            if (version == _lookupVersion)
            {
                SetBusy(false);
            }
        }
    }

    private async Task EnsureWebViewInitializedAsync()
    {
        if (_webViewReady || _webViewInitFailed) return;

        try
        {
            var env = await App.CurrentApp.GetSharedWebView2EnvironmentAsync();
            await DictWebView.EnsureCoreWebView2Async(env);

            var core = DictWebView.CoreWebView2;
            core.Settings.IsScriptEnabled = true;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Profile.PreferredColorScheme = _isDarkMode
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
            UpdateWebViewBackgroundColor();

            core.NavigationCompleted += Core_NavigationCompleted;
            core.WebMessageReceived += Core_WebMessageReceived;
            core.ContextMenuRequested += Core_ContextMenuRequested;

            _webViewReady = true;
        }
        catch (Exception ex)
        {
            _webViewInitFailed = true;
            WebViewErrorMessage.Text = $"未能加载 Microsoft Edge WebView2 Runtime：{ex.Message}\n请安装 Evergreen WebView2 Runtime 后重启应用。";
            WebViewErrorPanel.Visibility = Visibility.Visible;
        }
    }

    private async void Core_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        await ApplyThemeToWebViewAsync();
        await ApplyZoomToWebViewAsync();
        await ApplyShortcutsToWebViewAsync();

        long ver = _lookupVersion;
        if (_autoPronounceEnabled && TryConsumeAutoPronounce(ver))
        {
            await TriggerAutoPronounceFromDomAsync(ver, allowRetry: true);
        }
    }

    private void Core_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (!root.TryGetProperty("type", out var tProp)) return;
            string? msgType = tProp.GetString();

            switch (msgType)
            {
                case "lookup":
                {
                    if (root.TryGetProperty("word", out var wProp))
                    {
                        string? word = wProp.GetString();
                        string? context = root.TryGetProperty("context", out var cProp) ? cProp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(word))
                        {
                            DispatcherQueue.TryEnqueue(() =>
                                _ = LookupWordAsync(word, source: LookupSource.Dictionary, context: context, sourceLabel: "离线词典"));
                        }
                    }
                    break;
                }

                case "selection":
                {
                    string text = root.TryGetProperty("text", out var txtProp) ? txtProp.GetString() ?? string.Empty : string.Empty;
                    string context = root.TryGetProperty("context", out var ctxProp) ? ctxProp.GetString() ?? string.Empty : string.Empty;
                    bool isWord = root.TryGetProperty("isWord", out var wProp) && wProp.GetBoolean();
                    Rect rect = ReadRect(root);
                    if (string.IsNullOrWhiteSpace(text)) return;

                    var sel = new ActiveSelectionState(text.Trim(), context.Trim(), isWord, rect);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _activeSelection = sel;
                        if (AutoShowSelectionMenu)
                        {
                            ShowSelectionActionCard(sel);
                        }
                        else
                        {
                            SelectionActionCard.Visibility = Visibility.Collapsed;
                        }
                    });
                    break;
                }

                case "rightClick":
                {
                    string text = root.TryGetProperty("text", out var txtProp) ? txtProp.GetString() ?? string.Empty : string.Empty;
                    string context = root.TryGetProperty("context", out var ctxProp) ? ctxProp.GetString() ?? string.Empty : string.Empty;
                    bool isWord = root.TryGetProperty("isWord", out var wProp) && wProp.GetBoolean();
                    Rect rect = ReadRect(root);
                    if (string.IsNullOrWhiteSpace(text)) return;

                    var sel = new ActiveSelectionState(text.Trim(), context.Trim(), isWord, rect);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _activeSelection = sel;
                        ShowSelectionActionCard(sel);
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

                case "localSelectionShortcut":
                {
                    if (root.TryGetProperty("action", out var aProp) &&
                        aProp.TryGetInt32(out int actionId) &&
                        Enum.IsDefined(typeof(PdfSelectionAction), actionId))
                    {
                        var action = (PdfSelectionAction)actionId;
                        DispatcherQueue.TryEnqueue(() => TriggerSelectionAction(action));
                    }
                    break;
                }
            }
        }
        catch
        {
        }
    }

    private void Core_ContextMenuRequested(CoreWebView2 sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        if (!args.ContextMenuTarget.HasSelection) return;
        string selected = args.ContextMenuTarget.SelectionText ?? string.Empty;
        string cleaned = HtmlResourceRewriter.CleanSelectedLookupText(selected);
        if (string.IsNullOrWhiteSpace(cleaned)) return;

        var lookupItem = sender.Environment.CreateContextMenuItem(
            $"查词「{(cleaned.Length > 24 ? cleaned[..24] + "…" : cleaned)}」",
            null,
            CoreWebView2ContextMenuItemKind.Command);
        lookupItem.CustomItemSelected += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() => _ = LookupWordAsync(cleaned, source: LookupSource.Dictionary));
        };

        args.MenuItems.Insert(0, lookupItem);
    }

    private bool TryConsumeAutoPronounce(long version)
    {
        if (version <= 0 || _lastAutoPronouncedVersion == version) return false;
        _lastAutoPronouncedVersion = version;
        return true;
    }

    private async Task TriggerAutoPronounceFromDomAsync(long expectedVersion, bool allowRetry)
    {
        if (_lookupVersion != expectedVersion || DictWebView.CoreWebView2 is null) return;

        try
        {
            string raw = await DictWebView.CoreWebView2.ExecuteScriptAsync(ExtractAudioLinksJs);
            if (_lookupVersion != expectedVersion) return;

            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                string? firstUrl = doc.RootElement[0].GetString();
                if (!string.IsNullOrWhiteSpace(firstUrl))
                {
                    string quoted = JsonSerializer.Serialize(firstUrl);
                    await DictWebView.CoreWebView2.ExecuteScriptAsync($"window.__ereadPlayAudioUrl && window.__ereadPlayAudioUrl({quoted});");
                    return;
                }
            }

            if (allowRetry)
            {
                await Task.Delay(150);
                await TriggerAutoPronounceFromDomAsync(expectedVersion, allowRetry: false);
            }
        }
        catch
        {
        }
    }

    private void ShowNotFoundWithSuggestions(DictionaryLookupResult result)
    {
        EmptyDictsPanel.Visibility = Visibility.Collapsed;
        ReadyPlaceholderPanel.Visibility = Visibility.Collapsed;
        DictWebView.Visibility = Visibility.Collapsed;
        NotFoundPanel.Visibility = Visibility.Visible;

        NotFoundQueryText.Text = $"离线词典中未找到「{result.Query}」";
        SuggestionsList.Items.Clear();

        if (result.Suggestions.Count > 0)
        {
            SuggestionsHeaderText.Visibility = Visibility.Visible;
            foreach (var suggestion in result.Suggestions)
            {
                string word = suggestion;
                var chip = new Button
                {
                    Content = word,
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(10, 4, 10, 4),
                    CornerRadius = new CornerRadius(14),
                    FontSize = 12,
                    Background = ThemeHelper.SurfaceBrush(_isDarkMode),
                    BorderBrush = ThemeHelper.CardBorderBrush(_isDarkMode),
                    Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode)
                };
                chip.Click += (_, _) => _ = LookupWordAsync(word, source: LookupSource.Dictionary);
                SuggestionsList.Items.Add(chip);
            }
        }
        else
        {
            SuggestionsHeaderText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateSuggestionChipsTheme()
    {
        foreach (var item in SuggestionsList.Items)
        {
            if (item is Button chip)
            {
                chip.Background = ThemeHelper.SurfaceBrush(_isDarkMode);
                chip.BorderBrush = ThemeHelper.CardBorderBrush(_isDarkMode);
                chip.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
            }
        }
    }

    private void UpdateWebViewBackgroundColor()
    {
        DictWebView.DefaultBackgroundColor = _isDarkMode
            ? Color.FromArgb(255, 15, 23, 42)
            : Color.FromArgb(255, 248, 250, 252);
    }

    private async Task ApplyThemeToWebViewAsync()
    {
        if (!_webViewReady || DictWebView.CoreWebView2 is null) return;
        try
        {
            DictWebView.CoreWebView2.Profile.PreferredColorScheme = _isDarkMode
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
            string flag = _isDarkMode ? "true" : "false";
            await DictWebView.CoreWebView2.ExecuteScriptAsync(
                $"document.documentElement.classList.toggle('eread-dark', {flag});");
        }
        catch
        {
        }
    }

    private async Task ApplyZoomToWebViewAsync()
    {
        if (!_webViewReady || DictWebView.CoreWebView2 is null) return;
        try
        {
            string factor = (_zoomPercent / 100.0).ToString("0.00", CultureInfo.InvariantCulture);
            await DictWebView.CoreWebView2.ExecuteScriptAsync($"document.documentElement.style.zoom = '{factor}';");
        }
        catch
        {
        }
    }

    private async Task ApplyShortcutsToWebViewAsync()
    {
        if (!_webViewReady || DictWebView.CoreWebView2 is null) return;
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
            string shortcutsJson = JsonSerializer.Serialize(items);
            string script = $$"""
                (function() {
                  window.__ereadPdfShortcuts = {{shortcutsJson}};
                  if (window.__ereadDictShortcutInstalled) return;
                  window.__ereadDictShortcutInstalled = true;

                  function dispatchIfSelected(vk, ctrl, alt, shift) {
                    var list = window.__ereadPdfShortcuts;
                    if (!list || !list.length) return false;
                    var sel = window.getSelection ? window.getSelection() : null;
                    var selText = sel ? (sel.toString() || '').trim() : '';
                    if (!selText) return false;

                    for (var i = 0; i < list.length; i++) {
                      var item = list[i];
                      if (item.vk === vk &&
                          !!item.ctrl === !!ctrl &&
                          !!item.alt === !!alt &&
                          !!item.shift === !!shift) {
                        if (window.chrome && window.chrome.webview) {
                          window.chrome.webview.postMessage({ type: 'localSelectionShortcut', action: item.action });
                        }
                        return true;
                      }
                    }
                    return false;
                  }

                  document.addEventListener('keydown', function(e) {
                    if (e.repeat) return;
                    var el = e.target;
                    if (el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable)) return;
                    var vk = e.keyCode || e.which || 0;
                    if (!vk) return;
                    if (dispatchIfSelected(vk, e.ctrlKey, e.altKey, e.shiftKey)) {
                      e.preventDefault();
                      e.stopPropagation();
                    }
                  }, true);

                  document.addEventListener('mousedown', function(e) {
                    if (e.button !== 3 && e.button !== 4) return;
                    var vk = e.button === 3 ? 5 : 6;
                    if (dispatchIfSelected(vk, e.ctrlKey, e.altKey, e.shiftKey)) {
                      e.preventDefault();
                      e.stopPropagation();
                    }
                  }, true);
                })();
                """;
            await DictWebView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch
        {
        }
    }

    private static Rect ReadRect(JsonElement root)
    {
        if (root.TryGetProperty("rect", out var rProp) && rProp.ValueKind == JsonValueKind.Object)
        {
            double left = rProp.TryGetProperty("left", out var l) ? l.GetDouble() : 80;
            double top = rProp.TryGetProperty("top", out var t) ? t.GetDouble() : 80;
            double right = rProp.TryGetProperty("right", out var r) ? r.GetDouble() : left + 60;
            double bottom = rProp.TryGetProperty("bottom", out var b) ? b.GetDouble() : top + 24;
            return new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        }
        return new Rect(80, 80, 60, 24);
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
        double cardW = SelectionActionCard.ActualWidth > 0 ? SelectionActionCard.ActualWidth : 340;
        double cardH = SelectionActionCard.ActualHeight > 0 ? SelectionActionCard.ActualHeight : 78;

        var anchor = _activeSelection.AnchorRectDip;
        double centerX = anchor.Left + anchor.Width * 0.5;
        double left = Math.Clamp(centerX - cardW * 0.5, 8, Math.Max(8, vpW - cardW - 8));

        double belowTop = anchor.Bottom + 10;
        double aboveTop = anchor.Top - cardH - 10;
        double top = belowTop + cardH <= vpH - 8
            ? belowTop
            : (aboveTop >= 8 ? aboveTop : Math.Clamp(belowTop, 8, Math.Max(8, vpH - cardH - 8)));

        Canvas.SetLeft(SelectionActionCard, left);
        Canvas.SetTop(SelectionActionCard, top);
    }

    private void ShowToast(string message)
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
                await Task.Delay(2000, cts.Token);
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

    private void CardDictLookup_Click() => TriggerDictLookup();
    private void CardLiteralTranslate_Click() => TriggerLiteralTranslate();
    private void CardWhyTranslate_Click() => TriggerWhyTranslate();
    private void CardContextTranslate_Click() => TriggerContextTranslate();
    private void CardAiWordDeep_Click() => TriggerAiWordDeep();
    private void CardReadAloud_Click() => TriggerReadAloud();
    private void CardCopy_Click() => TriggerCopy();
    private void DismissSelectionButton_Click() => ClearSelection();

    private void TriggerDictLookup()
    {
        if (_activeSelection is null) return;
        string text = _activeSelection.SelectedText;
        string context = _activeSelection.ContextText;
        ClearSelection(notifyWebView: false);
        _ = LookupWordAsync(text, source: LookupSource.Dictionary, context: context, sourceLabel: "离线词典");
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

    private void ManageDictsButton_Click(object sender, RoutedEventArgs e) => ManageDictionariesRequested?.Invoke();

    private void DictWebView_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if ((ctrl & CoreVirtualKeyStates.Down) != CoreVirtualKeyStates.Down) return;

        int delta = e.GetCurrentPoint(DictWebView).Properties.MouseWheelDelta;
        AdjustZoom(delta > 0 ? 5 : -5);
        e.Handled = true;
    }
}
