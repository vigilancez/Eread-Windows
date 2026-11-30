using EreadWindows.Core.Models;
using EreadWindows.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace EreadWindows.Controls;

public sealed partial class GeminiPane : UserControl
{
    private readonly GeminiWebViewController _controller;
    private AiProviderKind _provider = AiProviderKind.Gemini;
    private int _zoomPercent = 100;
    private bool _compactModeEnabled = true;
    private bool _inputExpanded;
    private bool _initialized;
    private bool _isDarkMode;
    private GeminiWebStatus _lastStatus = GeminiWebStatus.Loading;

    public event Action<AiProviderKind>? ProviderChanged;
    public event Action<bool>? CompactModeChanged;
    public event Action<bool>? InputExpandedChanged;
    public event Action<int>? ZoomPercentChanged;
    public event Action<GeminiWebStatus>? StatusChanged;
    public event Action<string>? DictLookupRequested;
    public event Action<PdfSelectionAction>? PdfActionShortcutTriggered;

    public AiProviderKind Provider => _provider;
    public AiProviderDescriptor ProviderInfo => AiProviderCatalog.Get(_provider);
    public int ZoomPercent => _zoomPercent;
    public bool CompactModeEnabled => _compactModeEnabled;
    public bool InputExpanded => _inputExpanded;
    public GeminiWebStatus LastStatus => _lastStatus;

    public GeminiPane()
    {
        InitializeComponent();
        _controller = new GeminiWebViewController(DispatcherQueue);
        _controller.StatusChanged += Controller_StatusChanged;
        _controller.InitializationFailed += Controller_InitializationFailed;
        _controller.DictLookupRequested += word => DictLookupRequested?.Invoke(word);
        _controller.PdfActionShortcutTriggered += action => PdfActionShortcutTriggered?.Invoke(action);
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
    public void ResendLastPrompt() => _controller.ResendLastPrompt();
    public void OpenNewChat() => _controller.OpenNewChat();
    public void Reload() => _controller.Reload();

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

    public void SetDarkMode(bool isDark)
    {
        _isDarkMode = isDark;
        GeminiWebView.DefaultBackgroundColor = isDark
            ? Color.FromArgb(255, 15, 23, 42)
            : Colors.White;
        _controller.SetDarkMode(isDark);
    }

    public void UpdatePdfActionShortcuts(PdfActionShortcutSettings shortcuts)
    {
        _controller.UpdatePdfActionShortcuts(shortcuts);
    }

    public void AdjustZoom(int delta) => SetZoomPercent(_zoomPercent + delta);

    private void Controller_StatusChanged(GeminiWebStatus status)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _lastStatus = status;
            StatusChanged?.Invoke(status);
        });
    }

    private void Controller_InitializationFailed(string error)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            WebViewErrorMessage.Text = $"未能加载 Microsoft Edge WebView2 Runtime：{error}\n请前往 Microsoft 官网安装 Evergreen WebView2 Runtime 后重启应用。";
            WebViewErrorPanel.Visibility = Visibility.Visible;
        });
    }

    private void GeminiWebView_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if ((ctrl & CoreVirtualKeyStates.Down) != CoreVirtualKeyStates.Down) return;

        int delta = e.GetCurrentPoint(GeminiWebView).Properties.MouseWheelDelta;
        AdjustZoom(delta > 0 ? 5 : -5);
        e.Handled = true;
    }
}

