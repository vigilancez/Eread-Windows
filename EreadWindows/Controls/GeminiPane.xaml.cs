using System.Numerics;
using EreadWindows.Core.Models;
using EreadWindows.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace EreadWindows.Controls;

public sealed partial class GeminiPane : UserControl
{
    private sealed record ActiveSelectionState(
        string SelectedText,
        string ContextText,
        bool IsWord,
        Rect AnchorRectDip);

    private readonly GeminiWebViewController _controller;
    private AiProviderKind _provider = AiProviderKind.Gemini;
    private int _zoomPercent = 100;
    private bool _compactModeEnabled = true;
    private bool _inputExpanded;
    private bool _initialized;
    private bool _isDarkMode;
    private GeminiWebStatus _lastStatus = GeminiWebStatus.Loading;
    private ActiveSelectionState? _activeSelection;
    private CancellationTokenSource? _toastCts;

    public event Action<AiProviderKind>? ProviderChanged;
    public event Action<bool>? CompactModeChanged;
    public event Action<bool>? InputExpandedChanged;
    public event Action<int>? ZoomPercentChanged;
    public event Action<GeminiWebStatus>? StatusChanged;
    public event Action<string, string?>? DictLookupRequested;
    public event Action<string>? LiteralTranslateRequested;
    public event Action<string>? WhyTranslateRequested;
    public event Action<string, string>? ContextTranslateRequested;
    public event Action<string, string>? WordDeepAnalysisRequested;
    public event Action<string>? ReadAloudRequested;

    public AiProviderKind Provider => _provider;
    public AiProviderDescriptor ProviderInfo => AiProviderCatalog.Get(_provider);
    public int ZoomPercent => _zoomPercent;
    public bool CompactModeEnabled => _compactModeEnabled;
    public bool InputExpanded => _inputExpanded;
    public bool AutoShowSelectionMenu { get; private set; } = true;
    public bool HasActiveSelection => _activeSelection is not null;
    public GeminiWebStatus LastStatus => _lastStatus;

    public GeminiPane()
    {
        InitializeComponent();
        ViewportGrid.SizeChanged += (_, _) => RepositionActionCard();

        _controller = new GeminiWebViewController(DispatcherQueue);
        _controller.StatusChanged += Controller_StatusChanged;
        _controller.InitializationFailed += Controller_InitializationFailed;
        _controller.DictLookupRequested += (word, ctx) => DictLookupRequested?.Invoke(word, ctx);
        _controller.SelectionUpdated += Controller_SelectionUpdated;
        _controller.SelectionRectUpdated += Controller_SelectionRectUpdated;
        _controller.SelectionCleared += Controller_SelectionCleared;
        _controller.LocalSelectionShortcutTriggered += action => TriggerSelectionAction(action);
    }

    public async Task InitializeAsync(AiProviderKind provider, bool compactModeEnabled, int zoomPercent)
    {
        _provider = AiProviderCatalog.Normalize(provider);
        _compactModeEnabled = compactModeEnabled;
        _zoomPercent = Math.Clamp(zoomPercent, 50, 150);

        if (_initialized) return;
        _initialized = true;

        await _controller.InitializeAsync(GeminiWebView, _provider, _compactModeEnabled, _zoomPercent);
    }

    public void SetProvider(AiProviderKind provider, bool notify = true)
    {
        var normalized = AiProviderCatalog.Normalize(provider);
        bool changed = _provider != normalized;
        _provider = normalized;

        ClearSelection(notifyWebView: false);

        if (!AiProviderCatalog.Get(_provider).SupportsCompactMode && _inputExpanded)
        {
            _inputExpanded = false;
            InputExpandedChanged?.Invoke(false);
        }

        if (_initialized)
        {
            _controller.SetProvider(_provider);
        }
        else
        {
            _ = InitializeAsync(_provider, _compactModeEnabled, _zoomPercent);
        }

        if (changed && notify)
        {
            ProviderChanged?.Invoke(_provider);
        }
    }

    public void SendPrompt(string prompt)
    {
        if (!_initialized)
        {
            _ = InitializeAsync(_provider, _compactModeEnabled, _zoomPercent);
        }
        _controller.SendPrompt(prompt);
    }

    public void SetCompactMode(bool enabled, bool notify = false)
    {
        _compactModeEnabled = enabled;
        if (!enabled && _inputExpanded)
        {
            _inputExpanded = false;
            InputExpandedChanged?.Invoke(false);
        }
        _controller.SetCompactMode(enabled);
        if (notify)
        {
            CompactModeChanged?.Invoke(enabled);
        }
    }

    public void SetInputExpanded(bool expanded)
    {
        _inputExpanded = expanded;
        _controller.SetInputExpanded(_inputExpanded);
        InputExpandedChanged?.Invoke(_inputExpanded);
    }

    public void ToggleInputExpanded() => SetInputExpanded(!_inputExpanded);

    public void SetZoomPercent(int percent, bool notify = true)
    {
        int clamped = Math.Clamp(percent, 50, 150);
        if (clamped == _zoomPercent) return;
        _zoomPercent = clamped;
        _controller.SetZoomPercent(_zoomPercent);
        if (notify)
        {
            ZoomPercentChanged?.Invoke(_zoomPercent);
        }
    }

    public void AdjustZoom(int delta) => SetZoomPercent(_zoomPercent + delta);

    public void SetDarkMode(bool isDark)
    {
        _isDarkMode = isDark;
        try
        {
            GeminiWebView.DefaultBackgroundColor = isDark
                ? Color.FromArgb(255, 15, 23, 42)
                : Color.FromArgb(255, 255, 255, 255);
        }
        catch
        {
        }
        _controller.SetDarkMode(isDark);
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
        SelectionActionCard.UpdateShortcutTooltips(shortcuts);
        _controller.UpdatePdfActionShortcuts(shortcuts);
    }

    public void ClearSelection(bool notifyWebView = true)
    {
        _activeSelection = null;
        SelectionActionCard.Visibility = Visibility.Collapsed;
        if (notifyWebView)
        {
            _controller.ClearWebSelection();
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

    public void ResendLastPrompt() => _controller.ResendLastPrompt();
    public void OpenNewChat() => _controller.OpenNewChat();
    public void Reload() => _controller.Reload();

    private void Controller_SelectionUpdated(string selectedText, string contextText, bool isWord, Rect anchorRect, bool forceShowMenu)
    {
        var sel = new ActiveSelectionState(selectedText, contextText, isWord, anchorRect);
        _activeSelection = sel;
        if (forceShowMenu || AutoShowSelectionMenu)
        {
            ShowSelectionActionCard(sel);
        }
        else
        {
            SelectionActionCard.Visibility = Visibility.Collapsed;
        }
    }

    private void Controller_SelectionRectUpdated(Rect anchorRect)
    {
        if (_activeSelection is null) return;
        _activeSelection = _activeSelection with { AnchorRectDip = anchorRect };
        RepositionActionCard();
    }

    private void Controller_SelectionCleared()
    {
        _activeSelection = null;
        SelectionActionCard.Visibility = Visibility.Collapsed;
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
        DictLookupRequested?.Invoke(_activeSelection.SelectedText, _activeSelection.ContextText);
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

    private void Controller_StatusChanged(GeminiWebStatus status)
    {
        _lastStatus = status;
        DispatcherQueue.TryEnqueue(() => StatusChanged?.Invoke(status));
    }

    private void Controller_InitializationFailed(string message)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            WebViewErrorMessage.Text = message;
            WebViewErrorPanel.Visibility = Visibility.Visible;
        });
    }

    private void GeminiWebView_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if ((ctrl & CoreVirtualKeyStates.Down) != CoreVirtualKeyStates.Down) return;

        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        bool shiftDown = (shift & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        int delta = e.GetCurrentPoint(GeminiWebView).Properties.MouseWheelDelta;
        int step = shiftDown ? 5 : 1;
        AdjustZoom(delta > 0 ? step : -step);
        e.Handled = true;
    }
}
