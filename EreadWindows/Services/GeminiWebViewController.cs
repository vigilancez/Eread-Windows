using System.Text.Json;
using EreadWindows.Core.Ai;
using EreadWindows.Core.Dict;
using EreadWindows.Core.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;

namespace EreadWindows.Services;

/// <summary>
/// WinUI 3 WebView2 controller for embedded Gemini (https://gemini.google.com/app).
/// Faithfully ported from Android GeminiWebViewController.kt:
/// - Shares persistent CoreWebView2Environment (%LocalAppData%\Eread\WebView2Data) so Google
///   Sign-In persists permanently across restarts.
/// - Applies compact CSS mode (hiding top header/disclaimer and moving bottom input shell off-screen
///   via position: fixed; bottom: -1400px, NEVER display: none, and never activating on login pages).
/// - Injects prompts into Gemini's Quill/rich-textarea editor with execCommand + InputEvent fallback,
///   polls send button with Enter fallback, and reports status via window.chrome.webview.postMessage.
/// </summary>
public sealed class GeminiWebViewController
{
    public const string GeminiAppUrl = "https://gemini.google.com/app";

    private readonly DispatcherQueue _dispatcher;
    private WebView2? _webView;
    private AiProviderDescriptor _provider = AiProviderCatalog.Gemini;
    private bool _isInitialized;
    private bool _isPageLoaded;
    private string? _pendingPrompt;
    private string? _lastSentPrompt;
    private bool _compactModeEnabled = true;
    private bool _inputExpanded;
    private int _zoomPercent = 100;
    private bool _isDarkMode;
    private bool _clearComposerOnNextLoad = true;
    private PdfActionShortcutSettings _pdfShortcuts = new();

    public event Action<GeminiWebStatus>? StatusChanged;
    public event Action<string>? InitializationFailed;
    public event Action<string, string?>? DictLookupRequested;
    public event Action<string, string, bool, Rect, bool>? SelectionUpdated;
    public event Action<Rect>? SelectionRectUpdated;
    public event Action? SelectionCleared;
    public event Action<PdfSelectionAction>? LocalSelectionShortcutTriggered;

    public AiProviderKind Provider => _provider.Kind;
    public AiProviderDescriptor ProviderInfo => _provider;
    public bool CompactModeEnabled => _compactModeEnabled;
    public bool InputExpanded => _inputExpanded;
    public string? LastSentPrompt => _lastSentPrompt;
    public bool IsInitialized => _isInitialized;

    public GeminiWebViewController(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public async Task InitializeAsync(
        WebView2 webView,
        AiProviderKind provider,
        bool compactModeEnabled,
        int zoomPercent)
    {
        _webView = webView;
        _provider = AiProviderCatalog.Get(provider);
        _compactModeEnabled = compactModeEnabled;
        _zoomPercent = Math.Clamp(zoomPercent, 50, 150);

        if (_isInitialized)
        {
            return;
        }

        try
        {
            StatusChanged?.Invoke(GeminiWebStatus.Loading);
            var env = await App.CurrentApp.GetSharedWebView2EnvironmentAsync();
            await webView.EnsureCoreWebView2Async(env);

            var core = webView.CoreWebView2;
            core.Settings.IsScriptEnabled = true;
            core.Settings.AreDefaultScriptDialogsEnabled = true;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            core.Profile.PreferredColorScheme = _isDarkMode
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;

            core.NavigationStarting += Core_NavigationStarting;
            core.DOMContentLoaded += Core_DOMContentLoaded;
            core.NavigationCompleted += Core_NavigationCompleted;
            core.WebMessageReceived += Core_WebMessageReceived;
            core.NewWindowRequested += Core_NewWindowRequested;
            core.ContextMenuRequested += Core_ContextMenuRequested;

            _isInitialized = true;
            core.Navigate(_provider.HomeUrl);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(GeminiWebStatus.NeedsAction("WebView2 初始化失败"));
            InitializationFailed?.Invoke(ex.Message);
        }
    }

    public void SetProvider(AiProviderKind provider)
    {
        var next = AiProviderCatalog.Get(provider);
        bool changed = _provider.Kind != next.Kind;
        _provider = next;
        _pendingPrompt = null;

        if (!_provider.SupportsCompactMode)
        {
            _inputExpanded = false;
        }

        if (_webView?.CoreWebView2 is null)
        {
            return;
        }

        string currentUrl = _webView.CoreWebView2.Source ?? string.Empty;
        if (changed || !AiProviderCatalog.IsAppUrl(_provider.Kind, currentUrl))
        {
            _isPageLoaded = false;
            _clearComposerOnNextLoad = true;
            StatusChanged?.Invoke(GeminiWebStatus.Loading);
            _ = ClearComposerDraftJsAsync(clearEditorDom: false);
            _webView.CoreWebView2.Navigate(_provider.HomeUrl);
        }
    }

    public void SetCompactMode(bool enabled)
    {
        _compactModeEnabled = enabled;
        if (!enabled)
        {
            _inputExpanded = false;
        }
        _ = ApplyCompactModeJsAsync(focusEditor: false);
    }

    public void SetInputExpanded(bool expanded)
    {
        _inputExpanded = expanded;
        _ = ApplyCompactModeJsAsync(focusEditor: expanded);
    }

    public void SetZoomPercent(int zoomPercent)
    {
        _zoomPercent = Math.Clamp(zoomPercent, 50, 150);
        _ = ApplyZoomJsAsync();
    }

    public void SetDarkMode(bool isDark)
    {
        _isDarkMode = isDark;
        if (_webView?.CoreWebView2 is not null)
        {
            try
            {
                _webView.CoreWebView2.Profile.PreferredColorScheme = isDark
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Light;
            }
            catch
            {
            }
            _ = ApplySelectionAndShortcutHelperJsAsync();
        }
    }

    public void UpdatePdfActionShortcuts(PdfActionShortcutSettings shortcuts)
    {
        _pdfShortcuts = shortcuts.Clone();
        _ = ApplySelectionAndShortcutHelperJsAsync();
    }

    public void ClearWebSelection()
    {
        if (_webView?.CoreWebView2 is not null)
        {
            _ = _webView.CoreWebView2.ExecuteScriptAsync("window.__ereadClearSelection && window.__ereadClearSelection();");
        }
    }

    public void SendPrompt(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return;

        _lastSentPrompt = prompt;
        _clearComposerOnNextLoad = false;

        if (!_isInitialized || _webView?.CoreWebView2 is null)
        {
            _pendingPrompt = prompt;
            StatusChanged?.Invoke(GeminiWebStatus.Loading);
            return;
        }

        string currentUrl = _webView.CoreWebView2.Source ?? string.Empty;
        bool isAppUrl = AiProviderCatalog.IsAppUrl(_provider.Kind, currentUrl);
        if (!_isPageLoaded || !isAppUrl)
        {
            _pendingPrompt = prompt;
            if (AiProviderCatalog.IsAuthUrl(_provider.Kind, currentUrl))
            {
                StatusChanged?.Invoke(GeminiWebStatus.NeedsAction($"请先登录 {_provider.DisplayName}，登录后点击「重发」"));
            }
            else if (!isAppUrl)
            {
                StatusChanged?.Invoke(GeminiWebStatus.Loading);
                _webView.CoreWebView2.Navigate(_provider.HomeUrl);
            }
            else
            {
                StatusChanged?.Invoke(GeminiWebStatus.Loading);
            }
            return;
        }

        _pendingPrompt = null;
        StatusChanged?.Invoke(GeminiWebStatus.Sending);
        _ = InjectPromptIntoDomAsync(prompt);
    }

    public void ResendLastPrompt()
    {
        if (!string.IsNullOrWhiteSpace(_lastSentPrompt))
        {
            SendPrompt(_lastSentPrompt);
        }
        else
        {
            StatusChanged?.Invoke(GeminiWebStatus.NeedsAction("暂无可重发的提示词"));
        }
    }

    public void OpenNewChat()
    {
        _pendingPrompt = null;
        _clearComposerOnNextLoad = true;
        if (_webView?.CoreWebView2 is not null)
        {
            _ = ClearComposerDraftJsAsync(clearEditorDom: true);
            _webView.CoreWebView2.Navigate(_provider.NewChatUrl);
        }
    }

    public void Reload()
    {
        _pendingPrompt = null;
        _clearComposerOnNextLoad = true;
        if (_webView?.CoreWebView2 is not null)
        {
            _ = ClearComposerDraftJsAsync(clearEditorDom: true);
            _webView.CoreWebView2.Reload();
        }
    }

    public bool GoBackIfPossible()
    {
        if (_webView?.CoreWebView2 is { CanGoBack: true } core)
        {
            core.GoBack();
            return true;
        }
        return false;
    }

    private void Core_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        _isPageLoaded = false;
        _dispatcher.TryEnqueue(() => SelectionCleared?.Invoke());
        StatusChanged?.Invoke(GeminiWebStatus.Loading);
    }

    private async void Core_DOMContentLoaded(CoreWebView2 sender, CoreWebView2DOMContentLoadedEventArgs args)
    {
        await ApplyZoomJsAsync();
        await ApplySelectionAndShortcutHelperJsAsync();
        if (AiProviderCatalog.IsAppUrl(_provider.Kind, sender.Source))
        {
            if (_clearComposerOnNextLoad && _pendingPrompt is null)
            {
                await ClearComposerDraftJsAsync(clearEditorDom: false);
            }
            if (_provider.SupportsCompactMode)
            {
                await ApplyCompactModeJsAsync(focusEditor: false);
            }
        }
    }

    private async void Core_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        _isPageLoaded = true;
        string url = sender.Source ?? string.Empty;
        var activeProvider = _provider;
        bool shouldClearDraft = _clearComposerOnNextLoad && _pendingPrompt is null;
        _clearComposerOnNextLoad = false;

        if (AiProviderCatalog.IsAuthUrl(activeProvider.Kind, url))
        {
            StatusChanged?.Invoke(GeminiWebStatus.NeedsAction($"请先登录 {activeProvider.DisplayName}"));
        }
        else
        {
            StatusChanged?.Invoke(GeminiWebStatus.Ready);
        }

        await ApplyZoomJsAsync();
        await ApplySelectionAndShortcutHelperJsAsync();

        if (AiProviderCatalog.IsAppUrl(activeProvider.Kind, url))
        {
            if (shouldClearDraft)
            {
                await ClearComposerDraftJsAsync(clearEditorDom: true);
            }
            if (activeProvider.SupportsCompactMode)
            {
                await ApplyCompactModeJsAsync(focusEditor: false);
            }

            // Re-apply shortly after SPA hydration finishes
            _ = Task.Run(async () =>
            {
                await Task.Delay(700);
                _dispatcher.TryEnqueue(() =>
                {
                    if (_provider.Kind != activeProvider.Kind) return;
                    _ = ApplyZoomJsAsync();
                    _ = ApplySelectionAndShortcutHelperJsAsync();
                    if (shouldClearDraft && _pendingPrompt is null)
                    {
                        _ = ClearComposerDraftJsAsync(clearEditorDom: true, respectUserTyping: true);
                    }
                    if (activeProvider.SupportsCompactMode)
                    {
                        _ = ApplyCompactModeJsAsync(focusEditor: false);
                    }
                });
                if (activeProvider.SupportsCompactMode || shouldClearDraft)
                {
                    await Task.Delay(1100);
                    _dispatcher.TryEnqueue(() =>
                    {
                        if (_provider.Kind != activeProvider.Kind) return;
                        if (shouldClearDraft && _pendingPrompt is null)
                        {
                            _ = ClearComposerDraftJsAsync(clearEditorDom: true, respectUserTyping: true);
                        }
                        if (activeProvider.SupportsCompactMode)
                        {
                            _ = ApplyCompactModeJsAsync(focusEditor: false);
                        }
                    });
                }
            });

            if (_pendingPrompt is not null)
            {
                string queued = _pendingPrompt;
                _pendingPrompt = null;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(900);
                    _dispatcher.TryEnqueue(() =>
                    {
                        if (_provider.Kind != activeProvider.Kind) return;
                        StatusChanged?.Invoke(GeminiWebStatus.Sending);
                        _ = InjectPromptIntoDomAsync(queued);
                    });
                });
            }
        }
    }

    private void Core_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        // Keep OAuth and Gemini links inside the same WebView2 when navigating http(s)
        if (!string.IsNullOrWhiteSpace(args.Uri) &&
            (args.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             args.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            args.Handled = true;
            sender.Navigate(args.Uri);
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
            _dispatcher.TryEnqueue(() => DictLookupRequested?.Invoke(cleaned, null));
        };

        args.MenuItems.Insert(0, lookupItem);
    }

    private void Core_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (!root.TryGetProperty("type", out var typeProp))
            {
                return;
            }

            string? msgType = typeProp.GetString();

            if (msgType == "lookup" && root.TryGetProperty("word", out var wordProp))
            {
                string cleaned = HtmlResourceRewriter.CleanSelectedLookupText(wordProp.GetString() ?? string.Empty);
                string? context = root.TryGetProperty("context", out var cProp) ? cProp.GetString() : null;
                if (!string.IsNullOrWhiteSpace(cleaned))
                {
                    _dispatcher.TryEnqueue(() => DictLookupRequested?.Invoke(cleaned, context));
                }
                return;
            }

            if (msgType == "selection" || msgType == "rightClick")
            {
                string text = root.TryGetProperty("text", out var txtProp) ? txtProp.GetString() ?? string.Empty : string.Empty;
                string context = root.TryGetProperty("context", out var ctxProp) ? ctxProp.GetString() ?? string.Empty : string.Empty;
                bool isWord = root.TryGetProperty("isWord", out var wProp) && wProp.GetBoolean();
                Rect rect = ReadRect(root);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    bool forceShow = msgType == "rightClick";
                    _dispatcher.TryEnqueue(() => SelectionUpdated?.Invoke(text.Trim(), context.Trim(), isWord, rect, forceShow));
                }
                return;
            }

            if (msgType == "selectionRect")
            {
                Rect rect = ReadRect(root);
                _dispatcher.TryEnqueue(() => SelectionRectUpdated?.Invoke(rect));
                return;
            }

            if (msgType == "clearSelection")
            {
                _dispatcher.TryEnqueue(() => SelectionCleared?.Invoke());
                return;
            }

            if (msgType == "localSelectionShortcut" &&
                root.TryGetProperty("action", out var actionProp) &&
                actionProp.TryGetInt32(out int actionId) &&
                Enum.IsDefined(typeof(PdfSelectionAction), actionId))
            {
                var action = (PdfSelectionAction)actionId;
                _dispatcher.TryEnqueue(() => LocalSelectionShortcutTriggered?.Invoke(action));
                return;
            }

            if (msgType != "promptStatus")
            {
                return;
            }

            string status = root.TryGetProperty("status", out var sProp) ? sProp.GetString() ?? "" : "";
            string detail = root.TryGetProperty("detail", out var dProp) ? dProp.GetString() ?? "" : "";

            switch (status)
            {
                case "sent":
                    StatusChanged?.Invoke(GeminiWebStatus.Sent);
                    break;
                case "filled_only":
                    StatusChanged?.Invoke(GeminiWebStatus.NeedsAction(
                        string.IsNullOrWhiteSpace(detail) ? "已填入提示词，请点发送" : detail));
                    break;
                default:
                    StatusChanged?.Invoke(GeminiWebStatus.NeedsAction(
                        string.IsNullOrWhiteSpace(detail) ? $"请先登录 {_provider.DisplayName}，登录后点「重发」" : detail));
                    break;
            }
        }
        catch
        {
            // Ignore unrelated postMessage payloads from page scripts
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

    private string BuildShortcutsJson()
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
        return JsonSerializer.Serialize(items);
    }

    private async Task ApplySelectionAndShortcutHelperJsAsync()
    {
        if (_webView?.CoreWebView2 is null) return;

        string shortcutsJson = BuildShortcutsJson();

        string script = $$"""
            (function() {
              window.__ereadPdfShortcuts = {{shortcutsJson}};

              // Remove any legacy DOM lookup pill if present
              var oldPill = document.getElementById('eread-gemini-sel-popup');
              if (oldPill) oldPill.remove();

              if (window.__ereadGeminiHelperInstalled) return;
              window.__ereadGeminiHelperInstalled = true;
              window.__ereadUserTypedInComposer = false;

              function markUserComposerActivity(e) {
                if (e && e.isTrusted && isEditableNode(e.target)) {
                  window.__ereadUserTypedInComposer = true;
                }
              }
              document.addEventListener('beforeinput', markUserComposerActivity, true);
              document.addEventListener('paste', markUserComposerActivity, true);
              document.addEventListener('keydown', function(e) {
                if (e && e.isTrusted && !e.ctrlKey && !e.altKey && !e.metaKey && e.key && e.key.length === 1 && isEditableNode(e.target)) {
                  window.__ereadUserTypedInComposer = true;
                }
              }, true);

              function post(obj) {
                try {
                  if (window.chrome && window.chrome.webview) {
                    window.chrome.webview.postMessage(obj);
                  }
                } catch (e) {}
              }

              window.__ereadClearSelection = function() {
                try {
                  var sel = window.getSelection();
                  if (sel) sel.removeAllRanges();
                } catch (e) {}
              };

              function isEditableNode(node) {
                var el = node && node.nodeType === 1 ? node : (node && node.parentElement ? node.parentElement : null);
                while (el) {
                  var tag = (el.tagName || '').toUpperCase();
                  if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || tag === 'RICH-TEXTAREA') return true;
                  if (el.isContentEditable) return true;
                  el = el.parentElement;
                }
                return false;
              }

              function getBlockAncestor(node) {
                var el = node && node.nodeType === 3 ? node.parentElement : node;
                while (el && el !== document.body) {
                  var tag = (el.tagName || '').toUpperCase();
                  if (tag === 'P' || tag === 'LI' || tag === 'BLOCKQUOTE' || tag === 'DIV' || tag === 'TD' || tag === 'PRE') {
                    var txt = (el.innerText || el.textContent || '').trim();
                    if (txt.length >= 20) return el;
                  }
                  el = el.parentElement;
                }
                return document.body;
              }

              function extractContext(range, selectedText) {
                try {
                  var block = getBlockAncestor(range.startContainer);
                  var full = (block.innerText || block.textContent || '').replace(/\s+/g, ' ').trim();
                  if (!full) return '';
                  if (full.length <= 560) return full;
                  var cleanSel = (selectedText || '').replace(/\s+/g, ' ').trim();
                  var idx = cleanSel ? full.toLowerCase().indexOf(cleanSel.toLowerCase()) : -1;
                  if (idx < 0) return full.slice(0, 520);
                  var lo = Math.max(0, idx - 240);
                  var hi = Math.min(full.length, idx + cleanSel.length + 240);
                  while (lo > 0 && !/\s/.test(full[lo])) lo++;
                  while (hi < full.length && !/\s/.test(full[hi - 1])) hi--;
                  return full.slice(lo, hi).trim();
                } catch (e) {
                  return '';
                }
              }

              function getRangeRect(range) {
                try {
                  var r = range.getBoundingClientRect();
                  if (r && (r.width > 0 || r.height > 0)) {
                    return { left: r.left, top: r.top, right: r.right, bottom: r.bottom };
                  }
                  var rects = range.getClientRects();
                  if (rects && rects.length > 0) {
                    var f = rects[0];
                    return { left: f.left, top: f.top, right: f.right, bottom: f.bottom };
                  }
                } catch (e) {}
                return { left: 80, top: 80, right: 160, bottom: 105 };
              }

              function readCleanSelection() {
                var sel = window.getSelection ? window.getSelection() : null;
                if (!sel || sel.isCollapsed || sel.rangeCount === 0) return null;
                if (isEditableNode(sel.anchorNode) || isEditableNode(sel.focusNode)) return null;
                var text = (sel.toString() || '').trim();
                if (!text) return null;
                var range = sel.getRangeAt(0);
                var isWord = /^[A-Za-z][A-Za-z'\u2019-]*$/.test(text) && text.length <= 42;
                return {
                  text: text,
                  context: extractContext(range, text),
                  isWord: isWord,
                  rect: getRangeRect(range)
                };
              }

              document.addEventListener('mouseup', function(e) {
                if (e.button !== 0) return;
                if (isEditableNode(e.target)) return;
                setTimeout(function() {
                  var info = readCleanSelection();
                  if (!info) {
                    post({ type: 'clearSelection' });
                    return;
                  }
                  post({
                    type: 'selection',
                    text: info.text,
                    context: info.context,
                    isWord: info.isWord,
                    rect: info.rect
                  });
                }, 15);
              });

              document.addEventListener('contextmenu', function(e) {
                if (isEditableNode(e.target)) return;
                var info = readCleanSelection();
                if (info) {
                  e.preventDefault();
                  post({
                    type: 'rightClick',
                    text: info.text,
                    context: info.context,
                    isWord: info.isWord,
                    rect: info.rect
                  });
                }
              }, true);

              document.addEventListener('scroll', function() {
                var sel = window.getSelection ? window.getSelection() : null;
                if (!sel || sel.rangeCount === 0 || sel.isCollapsed) return;
                if (isEditableNode(sel.anchorNode) || isEditableNode(sel.focusNode)) return;
                post({ type: 'selectionRect', rect: getRangeRect(sel.getRangeAt(0)) });
              }, true);

              function dispatchIfSelected(vk, ctrl, alt, shift) {
                var list = window.__ereadPdfShortcuts;
                if (!list || !list.length) return false;
                var info = readCleanSelection();
                if (!info) return false;
                for (var i = 0; i < list.length; i++) {
                  var item = list[i];
                  if (item.vk === vk &&
                      !!item.ctrl === !!ctrl &&
                      !!item.alt === !!alt &&
                      !!item.shift === !!shift) {
                    post({ type: 'localSelectionShortcut', action: item.action });
                    return true;
                  }
                }
                return false;
              }

              document.addEventListener('keydown', function(e) {
                if (e.key === 'Escape') {
                  if (!isEditableNode(e.target) && !isEditableNode(document.activeElement)) {
                    window.__ereadClearSelection();
                    post({ type: 'clearSelection' });
                  }
                  return;
                }
                if (e.repeat) return;
                if (isEditableNode(e.target) || isEditableNode(document.activeElement)) return;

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

        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch
        {
        }
    }

    private async Task ApplyZoomJsAsync()
    {
        if (_webView?.CoreWebView2 is null) return;
        try
        {
            string factor = (_zoomPercent / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            await _webView.CoreWebView2.ExecuteScriptAsync($"document.documentElement.style.zoom = '{factor}';");
        }
        catch
        {
        }
    }

    private async Task ApplyCompactModeJsAsync(bool focusEditor)
    {
        if (_webView?.CoreWebView2 is null) return;
        string url = _webView.CoreWebView2.Source ?? string.Empty;
        if (!url.Contains("gemini.google.com", StringComparison.OrdinalIgnoreCase)) return;

        string compactFlag = _compactModeEnabled ? "true" : "false";
        string expandedFlag = _inputExpanded ? "true" : "false";
        string shouldFocusFlag = focusEditor ? "true" : "false";

        string script = $$"""
            (function() {
              if (!location.hostname || location.hostname.indexOf('gemini.google.com') === -1) return;

              var compactEnabled = {{compactFlag}};
              var inputExpanded = {{expandedFlag}};
              window.__ereadCompactEnabled = compactEnabled;
              window.__ereadInputExpanded = inputExpanded;

              var styleId = 'eread-gemini-compact-style';
              var styleEl = document.getElementById(styleId);
              if (!styleEl) {
                styleEl = document.createElement('style');
                styleEl.id = styleId;
                styleEl.textContent =
                  'html.eread-compact [data-eread-top-bar="1"] {' +
                  '  display: none !important;' +
                  '  height: 0 !important;' +
                  '  min-height: 0 !important;' +
                  '}' +
                  'html.eread-compact:not(.eread-input-expanded) [data-eread-input-shell="1"] {' +
                  '  position: fixed !important;' +
                  '  left: 0 !important;' +
                  '  right: 0 !important;' +
                  '  bottom: -1400px !important;' +
                  '  opacity: 0 !important;' +
                  '  pointer-events: none !important;' +
                  '  z-index: -1 !important;' +
                  '}' +
                  'html.eread-compact:not(.eread-input-expanded) hallucination-disclaimer,' +
                  'html.eread-compact:not(.eread-input-expanded) .disclaimer-container,' +
                  'html.eread-compact:not(.eread-input-expanded) [data-test-id="disclaimer"] {' +
                  '  display: none !important;' +
                  '}' +
                  'html.eread-compact .desktop-ogb-buffer {' +
                  '  display: none !important;' +
                  '  height: 0 !important;' +
                  '}' +
                  'html.eread-compact:not(.eread-input-expanded) chat-window-content,' +
                  'html.eread-compact:not(.eread-input-expanded) infinite-scroller,' +
                  'html.eread-compact:not(.eread-input-expanded) .chat-history,' +
                  'html.eread-compact:not(.eread-input-expanded) .conversation-container {' +
                  '  padding-bottom: 24px !important;' +
                  '  margin-bottom: 0 !important;' +
                  '}' +
                  'html.eread-compact chat-window,' +
                  'html.eread-compact .chat-container {' +
                  '  padding-top: 4px !important;' +
                  '}';
                (document.head || document.documentElement).appendChild(styleEl);
              }

              function findChatEditor() {
                var sels = [
                  '.ql-editor[contenteditable="true"]',
                  'rich-textarea .ql-editor',
                  'rich-textarea [contenteditable="true"]',
                  'div[contenteditable="true"][role="textbox"]'
                ];
                for (var i = 0; i < sels.length; i++) {
                  var el = document.querySelector(sels[i]);
                  if (el) return el;
                }
                return null;
              }

              function containsConversation(node) {
                if (!node || !node.querySelector) return false;
                return !!node.querySelector(
                  'infinite-scroller, chat-history, .chat-history, model-response, user-query, message-content, .conversation-container'
                );
              }

              function tagGeminiChrome() {
                var root = document.documentElement;
                if (!window.__ereadCompactEnabled) {
                  root.classList.remove('eread-compact');
                  root.classList.remove('eread-input-expanded');
                  return;
                }

                var editor = findChatEditor();
                if (!editor) {
                  // Do not hide anything on sign-in or non-chat pages
                  root.classList.remove('eread-compact');
                  return;
                }

                root.classList.add('eread-compact');
                if (window.__ereadInputExpanded) {
                  root.classList.add('eread-input-expanded');
                } else {
                  root.classList.remove('eread-input-expanded');
                }

                // 1. Tag the bottom input shell by walking up from the known editor safely
                if (!document.querySelector('[data-eread-input-shell="1"]')) {
                  var candidate = null;
                  var cur = editor.parentElement;
                  var maxH = Math.max(window.innerHeight * 0.62, 260);
                  while (cur && cur !== document.body && cur !== document.documentElement) {
                    var tag = (cur.tagName || '').toLowerCase();
                    if (tag === 'main' || tag === 'chat-window' || tag === 'bard-sidenav-content' || tag === 'bard-sidenav-container') {
                      break;
                    }
                    if (containsConversation(cur)) {
                      break;
                    }
                    var rect = cur.getBoundingClientRect();
                    if (rect.height > maxH) {
                      break;
                    }
                    candidate = cur;
                    if (tag === 'input-container' ||
                        (cur.className && typeof cur.className === 'string' && cur.className.indexOf('input-area-container') !== -1)) {
                      var p = cur.parentElement;
                      if (p && p !== document.body && !containsConversation(p)) {
                        var pTag = (p.tagName || '').toLowerCase();
                        var pRect = p.getBoundingClientRect();
                        if (pTag !== 'main' && pTag !== 'chat-window' && pRect.height <= maxH) {
                          candidate = p;
                        }
                      }
                      break;
                    }
                    cur = cur.parentElement;
                  }
                  if (candidate) {
                    candidate.setAttribute('data-eread-input-shell', '1');
                  }
                }

                // 2. Tag top header bar safely (never any node containing conversation or editor)
                var headerSels = [
                  'bard-sidenav-container header',
                  'header[role="banner"]',
                  'mobile-header',
                  'bard-header',
                  'top-bar-actions',
                  '.top-bar',
                  '.header-container'
                ];
                for (var h = 0; h < headerSels.length; h++) {
                  var hNodes = document.querySelectorAll(headerSels[h]);
                  for (var j = 0; j < hNodes.length; j++) {
                    var hn = hNodes[j];
                    if (hn.getAttribute('data-eread-top-bar') === '1') continue;
                    if (containsConversation(hn) || hn.contains(editor)) continue;
                    var hr = hn.getBoundingClientRect();
                    if (hr.height > 0 && hr.height <= 110 && hr.top <= 40) {
                      hn.setAttribute('data-eread-top-bar', '1');
                    }
                  }
                }
              }

              tagGeminiChrome();

              if (!window.__ereadCompactObserverInstalled) {
                window.__ereadCompactObserverInstalled = true;
                var timer = null;
                var obs = new MutationObserver(function() {
                  if (timer) return;
                  timer = setTimeout(function() {
                    timer = null;
                    tagGeminiChrome();
                  }, 250);
                });
                if (document.body) {
                  obs.observe(document.body, { childList: true, subtree: true });
                }
              }

              if (compactEnabled && inputExpanded && {{shouldFocusFlag}}) {
                var ed = findChatEditor();
                if (ed) {
                  try {
                    ed.scrollIntoView({ block: 'nearest' });
                    ed.focus();
                    var sel = window.getSelection();
                    if (sel && document.createRange) {
                      var range = document.createRange();
                      range.selectNodeContents(ed);
                      range.collapse(false);
                      sel.removeAllRanges();
                      sel.addRange(range);
                    }
                  } catch (e) {}
                }
              } else if (compactEnabled && !inputExpanded) {
                try {
                  if (document.activeElement && document.activeElement.blur) {
                    document.activeElement.blur();
                  }
                } catch (e) {}
              }
            })();
            """;

        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch
        {
        }
    }

    private async Task InjectPromptIntoDomAsync(string prompt)
    {
        if (_webView?.CoreWebView2 is null) return;
        string quotedPrompt = JsonSerializer.Serialize(prompt);
        string providerKey = _provider.Kind switch
        {
            AiProviderKind.ChatGpt => "chatgpt",
            AiProviderKind.DeepSeek => "deepseek",
            _ => "gemini"
        };
        string quotedProviderName = JsonSerializer.Serialize(_provider.DisplayName);

        string script = $$"""
            (function() {
              var promptText = {{quotedPrompt}};
              var providerKey = '{{providerKey}}';
              var providerName = {{quotedProviderName}};

              function notify(status, detail) {
                try {
                  if (window.chrome && window.chrome.webview) {
                    window.chrome.webview.postMessage({
                      type: 'promptStatus',
                      status: status,
                      detail: detail || ''
                    });
                  }
                } catch (e) {}
              }

              function findEditor() {
                var selectors;
                if (providerKey === 'chatgpt') {
                  selectors = [
                    '#prompt-textarea[contenteditable="true"]',
                    '.ProseMirror#prompt-textarea',
                    'textarea#prompt-textarea',
                    'div[contenteditable="true"][role="textbox"]',
                    'textarea'
                  ];
                } else if (providerKey === 'deepseek') {
                  selectors = [
                    'textarea#chat-input',
                    'textarea[placeholder*="DeepSeek"]',
                    'textarea[placeholder*="消息"]',
                    'textarea[placeholder*="Message"]',
                    'textarea',
                    'div[contenteditable="true"][role="textbox"]'
                  ];
                } else {
                  selectors = [
                    '.ql-editor[contenteditable="true"]',
                    'rich-textarea .ql-editor',
                    'rich-textarea [contenteditable="true"]',
                    'div[contenteditable="true"][role="textbox"]',
                    'div[contenteditable="true"][aria-label]',
                    'textarea'
                  ];
                }
                for (var i = 0; i < selectors.length; i++) {
                  var nodes = document.querySelectorAll(selectors[i]);
                  for (var j = 0; j < nodes.length; j++) {
                    var el = nodes[j];
                    var rect = el.getBoundingClientRect();
                    if (rect.width > 20 && rect.height > 10) {
                      return el;
                    }
                  }
                }
                return null;
              }

              function isButtonClickable(btn) {
                if (!btn) return false;
                if (btn.disabled) return false;
                if (btn.getAttribute('aria-disabled') === 'true') return false;
                var style = window.getComputedStyle(btn);
                if (!style || style.display === 'none' || style.visibility === 'hidden' || style.pointerEvents === 'none') {
                  return false;
                }
                var rect = btn.getBoundingClientRect();
                return rect.width > 0 && rect.height > 0;
              }

              function findSendButton(editor) {
                var selectors;
                if (providerKey === 'chatgpt') {
                  selectors = [
                    'button[data-testid="send-button"]',
                    'button#composer-submit-button',
                    'button[aria-label="Send prompt"]',
                    'button[aria-label="发送提示"]',
                    'button[aria-label*="Send"]',
                    'button[aria-label*="发送"]'
                  ];
                } else if (providerKey === 'deepseek') {
                  selectors = [
                    'button[data-testid="send-button"]',
                    'button[aria-label*="Send"]',
                    'button[aria-label*="发送"]',
                    '[role="button"][aria-label*="Send"]',
                    '[role="button"][aria-label*="发送"]'
                  ];
                } else {
                  selectors = [
                    'button.send-button',
                    'button[data-test-id="send-button"]',
                    'button[aria-label="Send message"]',
                    'button[aria-label="发送消息"]',
                    'button[aria-label="发送"]',
                    'button[aria-label*="Send"]',
                    'button[aria-label*="发送"]',
                    'button[aria-label*="Submit"]',
                    'button[mattooltip*="Send"]',
                    'button[mattooltip*="发送"]'
                  ];
                }

                for (var i = 0; i < selectors.length; i++) {
                  var nodes = document.querySelectorAll(selectors[i]);
                  for (var j = 0; j < nodes.length; j++) {
                    if (isButtonClickable(nodes[j])) {
                      return nodes[j];
                    }
                  }
                }

                if (providerKey === 'gemini') {
                  var allButtons = document.querySelectorAll('button');
                  for (var k = 0; k < allButtons.length; k++) {
                    var b = allButtons[k];
                    if (!isButtonClickable(b)) continue;
                    var icon = b.querySelector('mat-icon');
                    if (icon) {
                      var fontIcon = (icon.getAttribute('fonticon') || icon.textContent || '').toLowerCase();
                      if (fontIcon.indexOf('send') !== -1 || fontIcon.indexOf('arrow_upward') !== -1) {
                        return b;
                      }
                    }
                  }
                } else if (providerKey === 'deepseek' && editor) {
                  // DeepSeek renders an icon-only div[role="button"] at the bottom-right of the composer box
                  var container = editor.parentElement;
                  for (var depth = 0; depth < 5 && container && container !== document.body; depth++) {
                    var candidates = container.querySelectorAll('div[role="button"], button');
                    var best = null;
                    var bestRight = -1;
                    for (var m = 0; m < candidates.length; m++) {
                      var c = candidates[m];
                      if (!isButtonClickable(c)) continue;
                      if ((c.innerText || '').trim().length > 0) continue;
                      if (!c.querySelector('svg')) continue;
                      var r = c.getBoundingClientRect();
                      if (r.width >= 24 && r.width <= 52 && r.height >= 24 && r.height <= 52 && r.right > bestRight) {
                        bestRight = r.right;
                        best = c;
                      }
                    }
                    if (best) return best;
                    container = container.parentElement;
                  }
                }

                return null;
              }

              function getEditorText(editor) {
                if (!editor) return '';
                if (editor.tagName === 'TEXTAREA' || editor.tagName === 'INPUT') {
                  return (editor.value || '').trim();
                }
                return (editor.innerText || editor.textContent || '').trim();
              }

              function setNativeInputValue(el, value) {
                var proto = el.tagName === 'TEXTAREA'
                  ? window.HTMLTextAreaElement && window.HTMLTextAreaElement.prototype
                  : window.HTMLInputElement && window.HTMLInputElement.prototype;
                var desc = proto ? Object.getOwnPropertyDescriptor(proto, 'value') : null;
                if (desc && desc.set) {
                  desc.set.call(el, value);
                } else {
                  el.value = value;
                }
                el.dispatchEvent(new Event('input', { bubbles: true }));
                el.dispatchEvent(new Event('change', { bubbles: true }));
              }

              function scrollChatToBottom() {
                try {
                  var scroller = document.querySelector('infinite-scroller, .chat-history, chat-window-content');
                  if (scroller) {
                    scroller.scrollTop = scroller.scrollHeight;
                  }
                } catch (e) {}
              }

              var editor = findEditor();
              if (!editor) {
                notify('editor_not_found', '未找到 ' + providerName + ' 输入框（可能尚未登录）');
                return;
              }

              try {
                editor.focus({ preventScroll: true });
              } catch (e) {
                editor.focus();
              }

              function stripWs(s) {
                return (s || '').replace(/\s+/g, '');
              }

              function isPromptFullyInserted(ed, expected) {
                var exp = stripWs(expected);
                if (!exp) return true;
                var act = stripWs(getEditorText(ed));
                if (act.length < Math.floor(exp.length * 0.90)) return false;
                if (exp.length >= 12) {
                  var head = exp.slice(0, 10);
                  var tail = exp.slice(-10);
                  if (act.indexOf(head) === -1 || act.indexOf(tail) === -1) return false;
                }
                return true;
              }

              function clearContentEditable(ed) {
                try {
                  var selection = window.getSelection();
                  var range = document.createRange();
                  range.selectNodeContents(ed);
                  selection.removeAllRanges();
                  selection.addRange(range);
                  try { document.execCommand('delete', false); } catch (delErr) {}
                } catch (e) {}
                if (getEditorText(ed).length > 0) {
                  ed.innerHTML = '';
                }
              }

              function insertViaPasteEvent(ed, text) {
                try {
                  clearContentEditable(ed);
                  var dt = new DataTransfer();
                  dt.setData('text/plain', text);
                  var pasteEvt = new ClipboardEvent('paste', {
                    bubbles: true,
                    cancelable: true,
                    clipboardData: dt
                  });
                  ed.dispatchEvent(pasteEvt);
                } catch (e) {}
              }

              function insertViaParagraphNodes(ed, text) {
                ed.innerHTML = '';
                var normalized = (text || '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
                var lines = normalized.split('\n');
                for (var li = 0; li < lines.length; li++) {
                  var p = document.createElement('p');
                  if (lines[li].length > 0) {
                    p.textContent = lines[li];
                  } else {
                    p.appendChild(document.createElement('br'));
                  }
                  ed.appendChild(p);
                }
                try {
                  ed.dispatchEvent(new InputEvent('input', {
                    bubbles: true,
                    cancelable: true,
                    inputType: 'insertFromPaste',
                    data: text
                  }));
                } catch (e) {
                  ed.dispatchEvent(new Event('input', { bubbles: true }));
                }
              }

              function insertLineByLineViaExecCommand(ed, text) {
                try {
                  clearContentEditable(ed);
                  var normalized = (text || '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
                  var lines = normalized.split('\n');
                  for (var li = 0; li < lines.length; li++) {
                    if (li > 0) {
                      var brOk = false;
                      try { brOk = !!document.execCommand('insertLineBreak', false); } catch (e) { brOk = false; }
                      if (!brOk) {
                        document.execCommand('insertText', false, ' ');
                      }
                    }
                    if (lines[li].length > 0) {
                      document.execCommand('insertText', false, lines[li]);
                    }
                  }
                  return true;
                } catch (e) {
                  return false;
                }
              }

              function wakeEditorInputAtEnd(ed) {
                try {
                  ed.classList.remove('ql-blank');
                  ed.focus({ preventScroll: true });
                  var sel = window.getSelection();
                  var range = document.createRange();
                  range.selectNodeContents(ed);
                  range.collapse(false);
                  sel.removeAllRanges();
                  sel.addRange(range);
                  document.execCommand('insertText', false, ' ');
                } catch (e) {}
              }

              if (editor.tagName === 'TEXTAREA' || editor.tagName === 'INPUT') {
                setNativeInputValue(editor, promptText);
              } else if (providerKey === 'gemini') {
                // Gemini uses Quill + Angular: never pass raw '\n' into execCommand('insertText')
                // (Chromium treats '\n' as paragraph/Enter and can truncate or early-submit Line 1).
                // Insert line-by-line with Shift+Enter (insertLineBreak) so Quill keeps every line
                // AND Angular immediately activates the Send button.
                insertLineByLineViaExecCommand(editor, promptText);

                if (!isPromptFullyInserted(editor, promptText)) {
                  insertViaParagraphNodes(editor, promptText);
                  wakeEditorInputAtEnd(editor);
                }
              } else {
                // ChatGPT uses ProseMirror: native ClipboardEvent('paste') parses multiline
                // text/plain cleanly without truncating at '\n'.
                insertViaPasteEvent(editor, promptText);

                if (!isPromptFullyInserted(editor, promptText)) {
                  insertViaParagraphNodes(editor, promptText);
                }

                if (!isPromptFullyInserted(editor, promptText)) {
                  insertLineByLineViaExecCommand(editor, promptText);
                }
              }
              window.__ereadUserTypedInComposer = true;

              var attempts = 0;
              var maxAttempts = 16;
              function tryClickSend() {
                attempts++;
                var sendBtn = findSendButton(editor);
                if (sendBtn) {
                  sendBtn.click();
                  if (providerKey === 'gemini' && window.__ereadCompactEnabled && !window.__ereadInputExpanded) {
                    try { editor.blur(); } catch (e) {}
                  }
                  setTimeout(function() {
                    scrollChatToBottom();
                    if (window.__ereadPurgeSafeDraftStorage) {
                      window.__ereadPurgeSafeDraftStorage();
                    }
                  }, 350);
                  setTimeout(function() {
                    if (window.__ereadPurgeSafeDraftStorage) {
                      window.__ereadPurgeSafeDraftStorage();
                    }
                  }, 1200);
                  notify('sent', '');
                  return;
                }
                if (attempts < maxAttempts) {
                  setTimeout(tryClickSend, 150);
                } else {
                  try {
                    editor.focus();
                    editor.dispatchEvent(new KeyboardEvent('keydown', {
                      key: 'Enter',
                      code: 'Enter',
                      keyCode: 13,
                      which: 13,
                      bubbles: true,
                      cancelable: true
                    }));
                  } catch (e) {}
                  setTimeout(function() {
                    if (getEditorText(editor).length === 0) {
                      notify('sent', '');
                    } else {
                      notify('filled_only', '已填入内容，请点击发送按钮');
                    }
                  }, 280);
                }
              }
              setTimeout(tryClickSend, 220);
            })();
            """;

        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(GeminiWebStatus.NeedsAction($"注入脚本失败：{ex.Message}"));
        }
    }

    private async Task ClearComposerDraftJsAsync(bool clearEditorDom, bool respectUserTyping = false)
    {
        if (_webView?.CoreWebView2 is null) return;

        string allowPatternJs = JsonSerializer.Serialize(AiComposerDraftHelper.DraftKeyAllowPattern);
        string denyPatternJs = JsonSerializer.Serialize(AiComposerDraftHelper.SensitiveKeyDenyPattern);
        string clearDomFlag = clearEditorDom ? "true" : "false";
        string respectTypingFlag = respectUserTyping ? "true" : "false";
        string providerKey = _provider.Kind switch
        {
            AiProviderKind.ChatGpt => "chatgpt",
            AiProviderKind.DeepSeek => "deepseek",
            _ => "gemini"
        };

        string script = $$"""
            (function() {
              var allowRe = new RegExp({{allowPatternJs}}, 'i');
              var denyRe = new RegExp({{denyPatternJs}}, 'i');

              function purgeStorage(storage) {
                if (!storage) return;
                try {
                  var keys = [];
                  for (var i = 0; i < storage.length; i++) {
                    var k = storage.key(i);
                    if (k && allowRe.test(k) && !denyRe.test(k)) {
                      keys.push(k);
                    }
                  }
                  for (var j = 0; j < keys.length; j++) {
                    storage.removeItem(keys[j]);
                  }
                } catch (e) {}
              }

              window.__ereadPurgeSafeDraftStorage = function() {
                purgeStorage(window.localStorage);
                purgeStorage(window.sessionStorage);
              };

              if ({{respectTypingFlag}} && window.__ereadUserTypedInComposer) {
                return;
              }

              window.__ereadPurgeSafeDraftStorage();

              if (!{{clearDomFlag}}) return;

              var providerKey = '{{providerKey}}';
              var selectors = providerKey === 'chatgpt'
                ? ['#prompt-textarea[contenteditable="true"]', '.ProseMirror#prompt-textarea', 'textarea#prompt-textarea', 'div[contenteditable="true"][role="textbox"]']
                : providerKey === 'deepseek'
                  ? ['textarea#chat-input', 'textarea[placeholder*="DeepSeek"]', 'textarea[placeholder*="消息"]', 'textarea[placeholder*="Message"]', 'textarea']
                  : ['.ql-editor[contenteditable="true"]', 'rich-textarea .ql-editor', 'div[contenteditable="true"][role="textbox"]'];

              var editor = null;
              for (var s = 0; s < selectors.length && !editor; s++) {
                var nodes = document.querySelectorAll(selectors[s]);
                for (var n = 0; n < nodes.length; n++) {
                  var r = nodes[n].getBoundingClientRect();
                  if (r.width > 20 && r.height > 10) {
                    editor = nodes[n];
                    break;
                  }
                }
              }
              if (!editor) return;

              var currentText = (editor.tagName === 'TEXTAREA' || editor.tagName === 'INPUT')
                ? (editor.value || '').trim()
                : (editor.innerText || editor.textContent || '').trim();
              if (!currentText) return;

              if (editor.tagName === 'TEXTAREA' || editor.tagName === 'INPUT') {
                var proto = editor.tagName === 'TEXTAREA'
                  ? window.HTMLTextAreaElement && window.HTMLTextAreaElement.prototype
                  : window.HTMLInputElement && window.HTMLInputElement.prototype;
                var desc = proto ? Object.getOwnPropertyDescriptor(proto, 'value') : null;
                if (desc && desc.set) desc.set.call(editor, '');
                else editor.value = '';
                editor.dispatchEvent(new Event('input', { bubbles: true }));
                editor.dispatchEvent(new Event('change', { bubbles: true }));
              } else {
                try {
                  editor.focus({ preventScroll: true });
                  var sel = window.getSelection();
                  var range = document.createRange();
                  range.selectNodeContents(editor);
                  sel.removeAllRanges();
                  sel.addRange(range);
                  document.execCommand('delete', false);
                  sel.removeAllRanges();
                } catch (e) {}

                var remaining = (editor.innerText || editor.textContent || '').trim();
                if (remaining) {
                  editor.innerHTML = '<p><br></p>';
                  editor.dispatchEvent(new InputEvent('input', {
                    bubbles: true,
                    cancelable: true,
                    inputType: 'deleteContentBackward',
                    data: null
                  }));
                }
                try { editor.blur(); } catch (e) {}
              }

              window.__ereadPurgeSafeDraftStorage();
            })();
            """;

        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch
        {
        }
    }
}

