using System.Globalization;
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

    public event Action? ManageDictionariesRequested;
    public event Action<bool>? AutoPronounceChanged;
    public event Action<int>? ZoomPercentChanged;
    public event Action<string>? QueryChanged;
    public event Action<PdfSelectionAction>? PdfActionShortcutTriggered;

    public int ZoomPercent => _zoomPercent;
    public bool AutoPronounceEnabled => _autoPronounceEnabled;
    public string? LastQuery => _lastNavigatedWord;

    public DictionaryPane()
    {
        InitializeComponent();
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

    public void UpdatePdfActionShortcuts(PdfActionShortcutSettings shortcuts)
    {
        _pdfShortcuts = shortcuts.Clone();
        _ = ApplyShortcutsToWebViewAsync();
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
        bool recordHistory = true)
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
                _historyStore?.RecordLookupResult(result, source, pdfPageNumber);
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

            if (msgType == "lookup" && root.TryGetProperty("word", out var wProp))
            {
                string? word = wProp.GetString();
                if (!string.IsNullOrWhiteSpace(word))
                {
                    _ = LookupWordAsync(word, source: LookupSource.Dictionary);
                }
            }
            else if (msgType == "pdfActionShortcut" &&
                root.TryGetProperty("action", out var aProp) &&
                aProp.TryGetInt32(out int actionId) &&
                Enum.IsDefined(typeof(PdfSelectionAction), actionId))
            {
                var action = (PdfSelectionAction)actionId;
                DispatcherQueue.TryEnqueue(() => PdfActionShortcutTriggered?.Invoke(action));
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
                if (!b.IsBound || b.IsMouseSideButton) continue;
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
                  document.addEventListener('keydown', function(e) {
                    if (e.repeat) return;
                    var el = e.target;
                    if (el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable)) return;
                    var list = window.__ereadPdfShortcuts;
                    if (!list || !list.length) return;
                    var vk = e.keyCode || e.which || 0;
                    if (!vk) return;
                    for (var i = 0; i < list.length; i++) {
                      var item = list[i];
                      if (item.vk === vk &&
                          !!item.ctrl === !!e.ctrlKey &&
                          !!item.alt === !!e.altKey &&
                          !!item.shift === !!e.shiftKey) {
                        var sel = window.getSelection ? window.getSelection() : null;
                        var selText = sel ? (sel.toString() || '').trim() : '';
                        if (item.action === 5 && selText.length > 0) return;
                        if (item.action === 0 && selText.length > 0 && selText.length <= 80) {
                          e.preventDefault();
                          e.stopPropagation();
                          if (window.chrome && window.chrome.webview) {
                            window.chrome.webview.postMessage({ type: 'lookup', word: selText });
                          }
                          return;
                        }
                        e.preventDefault();
                        e.stopPropagation();
                        if (window.chrome && window.chrome.webview) {
                          window.chrome.webview.postMessage({ type: 'pdfActionShortcut', action: item.action });
                        }
                        return;
                      }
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
