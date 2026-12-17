using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using EreadWindows.Core.Ai;
using EreadWindows.Core.Documents;
using EreadWindows.Core.Models;
using EreadWindows.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace EreadWindows.Controls;

public sealed partial class WebReaderPane : UserControl
{
    private sealed record ActiveSelectionState(
        string SelectedText,
        string ContextText,
        bool IsWord,
        Rect AnchorRectDip);

    private LocalDictServer? _localServer;
    private bool _webViewReady;
    private bool _webViewInitFailed;
    private bool _isDarkMode;
    private WebSearchEngineKind _searchEngine = WebSearchEngineKind.Bing;
    private PdfActionShortcutSettings _pdfShortcuts = new();
    private ActiveSelectionState? _activeSelection;
    private (string Word, long TickMs) _lastWordLookupDispatch = (string.Empty, 0);
    private CancellationTokenSource? _toastCts;

    private string? _currentExternalUrl;
    private string _currentPageTitle = "英文精读起始页";
    private readonly Dictionary<string, string> _virtualHostToFolder = new(StringComparer.OrdinalIgnoreCase);

    public bool AutoShowSelectionMenu { get; private set; } = true;
    public bool HasActiveSelection => _activeSelection is not null;
    public bool IsOnStartPage => string.IsNullOrWhiteSpace(_currentExternalUrl);
    public string? CurrentExternalUrl => _currentExternalUrl;
    public string CurrentPageTitle => _currentPageTitle;
    public bool CanGoBack => _webViewReady && (WebBrowserView.CoreWebView2?.CanGoBack ?? false);
    public bool CanGoForward => _webViewReady && (WebBrowserView.CoreWebView2?.CanGoForward ?? false);

    public event Action<string, string, string>? DictLookupRequested;
    public event Action<string>? LiteralTranslateRequested;
    public event Action<string>? WhyTranslateRequested;
    public event Action<string, string>? ContextTranslateRequested;
    public event Action<string, string>? WordDeepAnalysisRequested;
    public event Action<string>? ReadAloudRequested;
    public event Action<string?, string>? NavigationStateChanged;
    public event Action<string>? OpenNewWebTabRequested;
    public event Action<string>? StartPageSearchRequested;
    public event Action<string>? FileDropped;
    public event Action<PdfSelectionAction>? SelectionActionShortcutTriggered;
    public event Action<int, bool, bool>? HostShortcutTriggered;

    public WebReaderPane()
    {
        InitializeComponent();
        ViewportGrid.SizeChanged += (_, _) => RepositionActionCard();
    }

    public void AttachServer(LocalDictServer localServer, WebSearchEngineKind searchEngine)
    {
        _localServer = localServer;
        _searchEngine = searchEngine;
    }

    public void SetSearchEngine(WebSearchEngineKind engine)
    {
        _searchEngine = engine;
        if (IsOnStartPage && _webViewReady)
        {
            NavigateToStartPageInternal();
        }
    }

    public async Task NavigateToUrlOrStartPageAsync(string? externalUrl)
    {
        ClearSelection(notifyWebView: false);
        await EnsureWebViewInitializedAsync();
        if (!_webViewReady || WebBrowserView.CoreWebView2 is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(externalUrl))
        {
            _currentExternalUrl = null;
            _currentPageTitle = "英文精读起始页";
            NavigateToStartPageInternal();
            NavigationStateChanged?.Invoke(null, _currentPageTitle);
            return;
        }

        string target = externalUrl.Trim();
        if (LocalWebMappingHelper.TryParseLocalInput(target, out var localTarget))
        {
            if (!File.Exists(localTarget.FilePath))
            {
                ShowToast("本地网页文件不存在或已被移动");
                return;
            }

            WebBrowserView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                localTarget.VirtualHostName,
                localTarget.FolderPath,
                CoreWebView2HostResourceAccessKind.Allow);
            _virtualHostToFolder[localTarget.VirtualHostName] = localTarget.FolderPath;

            _currentExternalUrl = localTarget.DisplayPath;
            _currentPageTitle = WebNavigationHelper.DeriveShortTitleFromUrl(localTarget.DisplayPath);
            UpdateWebViewBackgroundColor();
            WebBrowserView.CoreWebView2.Navigate(localTarget.VirtualUrl);
            NavigationStateChanged?.Invoke(_currentExternalUrl, _currentPageTitle);
            return;
        }

        _currentExternalUrl = target;
        _currentPageTitle = WebNavigationHelper.DeriveShortTitleFromUrl(target);
        UpdateWebViewBackgroundColor();
        WebBrowserView.CoreWebView2.Navigate(target);
        NavigationStateChanged?.Invoke(_currentExternalUrl, _currentPageTitle);
    }

    public void GoBack()
    {
        if (CanGoBack)
        {
            ClearSelection(notifyWebView: false);
            WebBrowserView.CoreWebView2?.GoBack();
        }
    }

    public void GoForward()
    {
        if (CanGoForward)
        {
            ClearSelection(notifyWebView: false);
            WebBrowserView.CoreWebView2?.GoForward();
        }
    }

    public void Reload()
    {
        if (!_webViewReady || WebBrowserView.CoreWebView2 is null) return;
        ClearSelection(notifyWebView: false);
        if (IsOnStartPage)
        {
            NavigateToStartPageInternal();
        }
        else
        {
            WebBrowserView.CoreWebView2.Reload();
        }
    }

    public void SetDarkMode(bool isDark)
    {
        _isDarkMode = isDark;
        UpdateWebViewBackgroundColor();
        if (_webViewReady && WebBrowserView.CoreWebView2 is not null && IsOnStartPage)
        {
            NavigateToStartPageInternal();
        }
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

    public void ClearSelection(bool notifyWebView = true)
    {
        _activeSelection = null;
        SelectionActionCard.Visibility = Visibility.Collapsed;
        if (notifyWebView && _webViewReady && WebBrowserView.CoreWebView2 is not null)
        {
            _ = WebBrowserView.CoreWebView2.ExecuteScriptAsync("window.__ereadClearSelection && window.__ereadClearSelection();");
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
            var controllerOptions = env.CreateCoreWebView2ControllerOptions();
            controllerOptions.ProfileName = "WebReader";
            await WebBrowserView.EnsureCoreWebView2Async(env, controllerOptions);

            var core = WebBrowserView.CoreWebView2;
            core.Settings.IsScriptEnabled = true;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            // Keep web pages strictly unaffected by Eread's dark mode toggle
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;
            UpdateWebViewBackgroundColor();

            await core.AddScriptToExecuteOnDocumentCreatedAsync(WebReaderScriptBuilder.BuildInjectedScript());

            core.NavigationStarting += Core_NavigationStarting;
            core.NavigationCompleted += Core_NavigationCompleted;
            core.SourceChanged += Core_SourceChanged;
            core.DocumentTitleChanged += Core_DocumentTitleChanged;
            core.WebMessageReceived += Core_WebMessageReceived;
            core.NewWindowRequested += Core_NewWindowRequested;

            _webViewReady = true;
        }
        catch (Exception ex)
        {
            _webViewInitFailed = true;
            ShowToast($"网页阅读器初始化失败：{ex.Message}");
        }
    }

    private void NavigateToStartPageInternal()
    {
        if (!_webViewReady || WebBrowserView.CoreWebView2 is null || _localServer is null || !_localServer.IsRunning)
        {
            return;
        }

        string darkParam = _isDarkMode ? "1" : "0";
        string engineParam = _searchEngine == WebSearchEngineKind.Google ? "google" : "bing";
        string url = $"{_localServer.BaseUrl}/reader/start?dark={darkParam}&engine={engineParam}";
        WebBrowserView.CoreWebView2.Navigate(url);
    }

    private bool IsLocalStartPageUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri) || _localServer is null || !_localServer.IsRunning)
        {
            return false;
        }

        return uri.StartsWith(_localServer.BaseUrl + "/reader/start", StringComparison.OrdinalIgnoreCase);
    }

    private void Core_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.Uri) &&
            args.Uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            args.Cancel = true;
            string droppedUri = args.Uri;
            DispatcherQueue.TryEnqueue(() => HandleDroppedFileUri(droppedUri));
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            ClearSelection(notifyWebView: false);
            LoadingBar.Visibility = IsLocalStartPageUri(args.Uri) ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    private void HandleDroppedFileUri(string rawUri)
    {
        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var fileUri) || !fileUri.IsFile)
        {
            ShowToast("无法识别拖入的本地路径");
            return;
        }

        string localPath = fileUri.LocalPath;
        if (File.Exists(localPath))
        {
            if (SupportedReadingFormats.IsSupportedFile(localPath))
            {
                FileDropped?.Invoke(localPath);
            }
            else
            {
                ShowToast("暂不支持该文件格式（支持 PDF / EPUB / TXT / Markdown / HTML）");
            }
            return;
        }

        if (Directory.Exists(localPath) &&
            LocalWebMappingHelper.TryParseLocalInput(localPath, out var dirTarget))
        {
            FileDropped?.Invoke(dirTarget.FilePath);
            return;
        }

        ShowToast("暂不支持该文件或目录（需包含 index.html）");
    }

    private void Core_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            LoadingBar.Visibility = Visibility.Collapsed;
            SyncLocationFromCore(sender);
            await ApplyShortcutsToWebViewAsync();
        });
    }

    private void Core_SourceChanged(CoreWebView2 sender, CoreWebView2SourceChangedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() => SyncLocationFromCore(sender));
    }

    private void Core_DocumentTitleChanged(CoreWebView2 sender, object args)
    {
        DispatcherQueue.TryEnqueue(() => SyncLocationFromCore(sender));
    }

    private void SyncLocationFromCore(CoreWebView2 core)
    {
        string rawUrl = core.Source ?? string.Empty;
        if (IsLocalStartPageUri(rawUrl))
        {
            _currentExternalUrl = null;
            _currentPageTitle = "英文精读起始页";
        }
        else if (!string.IsNullOrWhiteSpace(rawUrl) && !rawUrl.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            string resolvedUrl = LocalWebMappingHelper.TryResolveVirtualUrlToDisplayPath(
                rawUrl,
                _virtualHostToFolder,
                out string displayPath,
                out _)
                ? displayPath
                : rawUrl;

            _currentExternalUrl = resolvedUrl;
            string docTitle = (core.DocumentTitle ?? string.Empty).Trim();
            _currentPageTitle = string.IsNullOrWhiteSpace(docTitle)
                ? WebNavigationHelper.DeriveShortTitleFromUrl(resolvedUrl)
                : docTitle;
        }

        UpdateWebViewBackgroundColor();
        NavigationStateChanged?.Invoke(_currentExternalUrl, _currentPageTitle);
    }

    private void Core_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        // Default: open target="_blank" links cleanly inside the current web tab instead of exploding tabs
        args.Handled = true;
        if (string.IsNullOrWhiteSpace(args.Uri))
        {
            return;
        }

        if (args.Uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            string targetFileUri = args.Uri;
            DispatcherQueue.TryEnqueue(async () => await NavigateToUrlOrStartPageAsync(targetFileUri));
            return;
        }

        if (args.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            args.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ClearSelection(notifyWebView: false);
                sender.Navigate(args.Uri);
            });
        }
    }

    private void Core_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            string raw = args.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(raw)) return;

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() ?? string.Empty : string.Empty;

            switch (type)
            {
                case "startPageNavigate":
                {
                    string query = root.TryGetProperty("query", out var qProp) ? qProp.GetString() ?? string.Empty : string.Empty;
                    if (!string.IsNullOrWhiteSpace(query))
                    {
                        DispatcherQueue.TryEnqueue(() => StartPageSearchRequested?.Invoke(query));
                    }
                    break;
                }

                case "openNewTab":
                {
                    string url = root.TryGetProperty("url", out var uProp) ? uProp.GetString() ?? string.Empty : string.Empty;
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        if (LocalWebMappingHelper.TryResolveVirtualUrlToDisplayPath(url, _virtualHostToFolder, out string mappedDisplayPath, out _))
                        {
                            url = mappedDisplayPath;
                        }
                        DispatcherQueue.TryEnqueue(() => OpenNewWebTabRequested?.Invoke(url));
                    }
                    break;
                }

                case "selection":
                {
                    string text = root.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty;
                    string context = root.TryGetProperty("context", out var cProp) ? cProp.GetString() ?? string.Empty : string.Empty;
                    bool isWord = root.TryGetProperty("isWord", out var wProp) && wProp.GetBoolean();
                    Rect rect = ReadRect(root);
                    if (string.IsNullOrWhiteSpace(text)) return;

                    var selection = new ActiveSelectionState(text.Trim(), context.Trim(), isWord, rect);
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

                        DispatchWordLookup(selection);
                    });
                    break;
                }

                case "rightClick":
                {
                    string text = root.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty;
                    string context = root.TryGetProperty("context", out var cProp) ? cProp.GetString() ?? string.Empty : string.Empty;
                    bool isWord = root.TryGetProperty("isWord", out var wProp) && wProp.GetBoolean();
                    Rect rect = ReadRect(root);
                    if (string.IsNullOrWhiteSpace(text)) return;

                    var selection = new ActiveSelectionState(text.Trim(), context.Trim(), isWord, rect);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _activeSelection = selection;
                        ShowSelectionActionCard(selection);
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
            Debug.WriteLine($"[WebReaderPane] WebMessage parse error: {ex.Message}");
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
        if (_activeSelection is null)
        {
            SelectionActionCard.Visibility = Visibility.Collapsed;
            return;
        }

        double vpW = ViewportGrid.ActualWidth;
        double vpH = ViewportGrid.ActualHeight;
        if (vpW <= 0 || vpH <= 0) return;

        var anchor = _activeSelection.AnchorRectDip;
        if (anchor.Bottom < 0 || anchor.Top > vpH)
        {
            SelectionActionCard.Visibility = Visibility.Collapsed;
            return;
        }

        if (SelectionActionCard.Visibility != Visibility.Visible)
        {
            if (!AutoShowSelectionMenu) return;
            SelectionActionCard.Visibility = Visibility.Visible;
        }

        SelectionActionCard.UpdateResponsiveLayout(vpW);
        SelectionActionCard.UpdateLayout();
        double cardW = SelectionActionCard.ActualWidth > 0 ? SelectionActionCard.ActualWidth : 380;
        double cardH = SelectionActionCard.ActualHeight > 0 ? SelectionActionCard.ActualHeight : 78;

        double centerX = anchor.Left + anchor.Width * 0.5;
        double left = Math.Clamp(centerX - cardW * 0.5, 10, Math.Max(10, vpW - cardW - 10));

        double belowTop = anchor.Bottom + 10;
        double aboveTop = anchor.Top - cardH - 10;
        double top = belowTop + cardH <= vpH - 10
            ? belowTop
            : (aboveTop >= 10 ? aboveTop : Math.Clamp(belowTop, 10, Math.Max(10, vpH - cardH - 10)));

        Canvas.SetLeft(SelectionActionCard, left);
        Canvas.SetTop(SelectionActionCard, top);
    }

    private void DispatchWordLookup(ActiveSelectionState selection, bool allowRapidRepeat = false)
    {
        string word = GeminiPromptBuilder.CleanTappedWord(selection.SelectedText);
        if (string.IsNullOrWhiteSpace(word)) return;

        long nowMs = Environment.TickCount64;
        if (!allowRapidRepeat &&
            string.Equals(_lastWordLookupDispatch.Word, word, StringComparison.OrdinalIgnoreCase) &&
            nowMs - _lastWordLookupDispatch.TickMs < 450)
        {
            return;
        }

        _lastWordLookupDispatch = (word, nowMs);
        string sourceLabel = WebNavigationHelper.FormatWebSourceLabel(_currentPageTitle, _currentExternalUrl);
        DictLookupRequested?.Invoke(word, selection.ContextText, sourceLabel);
    }

    private void UpdateWebViewBackgroundColor()
    {
        try
        {
            WebBrowserView.DefaultBackgroundColor = (IsOnStartPage && _isDarkMode)
                ? Windows.UI.Color.FromArgb(255, 20, 25, 35)
                : Windows.UI.Color.FromArgb(255, 255, 255, 255);
        }
        catch
        {
        }
    }

    private async Task ApplyShortcutsToWebViewAsync()
    {
        if (!_webViewReady || WebBrowserView.CoreWebView2 is null) return;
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
            await WebBrowserView.CoreWebView2.ExecuteScriptAsync(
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

