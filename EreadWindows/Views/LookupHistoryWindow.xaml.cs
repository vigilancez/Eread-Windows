using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using EreadWindows.Core.Dict;
using EreadWindows.Core.Models;
using EreadWindows.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace EreadWindows.Views;

public sealed record LookupHistoryPageChip(int PageNumber, string Label);

public sealed class LookupHistoryItemViewModel : INotifyPropertyChanged
{
    private bool _isContextExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Word { get; init; }
    public required int Count { get; init; }
    public required string CountBadgeText { get; init; }
    public required SolidColorBrush CountBadgeBg { get; init; }
    public required SolidColorBrush CountBadgeFg { get; init; }
    public required string FirstLookedUpText { get; init; }
    public required IReadOnlyList<LookupHistoryPageChip> PageChips { get; init; }
    public string SourceText { get; init; } = string.Empty;
    public string ContextText { get; init; } = string.Empty;

    public bool IsContextExpanded
    {
        get => _isContextExpanded;
        set
        {
            if (_isContextExpanded == value) return;
            _isContextExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsContextExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ContextMaxLines)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ContextToggleText)));
        }
    }

    public Visibility PagesVisibility => PageChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SourceVisibility => !string.IsNullOrWhiteSpace(SourceText) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ContextVisibility => !string.IsNullOrWhiteSpace(ContextText) ? Visibility.Visible : Visibility.Collapsed;
    public int ContextMaxLines => _isContextExpanded ? 0 : 2;
    public string ContextToggleText => _isContextExpanded ? "收起" : "展开全文";
    public Visibility ToggleHintVisibility => ContextText.Length > 85 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// Standalone floating window for lookup history &amp; vocabulary statistics,
/// positioned at the upper-center of the active screen.
/// </summary>
public sealed partial class LookupHistoryWindow : Window
{
    private const double DefaultWidthDip = 540.0;
    private const double DefaultHeightDip = 560.0;
    private const double DragThresholdPx = 4.0;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private readonly LookupHistoryStore _historyStore;
    private readonly WindowId _ownerWindowId;
    private readonly AppWindow _appWindow;
    private readonly IntPtr _windowHandle;

    private bool _isDarkMode;
    private bool _isAlwaysOnTop = true;
    private bool _isModalDialogOpen;
    private bool _isPositionInitialized;
    private bool _headerDragPending;
    private Point _headerDragStartPt;

    private LookupHistorySortOrder _sortOrder = LookupHistorySortOrder.FirstLookedUpDescending;
    private int _minCount = 1;
    private List<LookupHistoryEntry> _currentFilteredHistory = new();
    private readonly HashSet<string> _expandedContextWords = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _toastCts;

    public event Action<string>? WordLookupRequested;
    public event Action<RectInt32>? BoundsChanged;
    public Func<int, (bool Success, string? Message)>? PdfPageJumpHandler { get; set; }

    public LookupHistoryWindow(
        LookupHistoryStore historyStore,
        WindowId ownerWindowId,
        bool isDarkMode,
        RectInt32? savedBounds = null,
        RectInt32? defaultAnchorRectPx = null)
    {
        _historyStore = historyStore;
        _ownerWindowId = ownerWindowId;
        _isDarkMode = isDarkMode;

        InitializeComponent();

        _windowHandle = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_windowHandle);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        ConfigureWindowChrome();
        ApplyInitialBounds(savedBounds, defaultAnchorRectPx);
        ApplyTheme(_isDarkMode);
        UpdatePinButtonVisual();
        UpdateFilterButtonStyles();

        _appWindow.Changed += AppWindow_Changed;
        _historyStore.Changed += HistoryStore_Changed;
        Closed += LookupHistoryWindow_Closed;
        _isPositionInitialized = true;

        RefreshHistoryView();
    }

    public void SetDarkMode(bool isDark)
    {
        ApplyTheme(isDark);
        UpdatePinButtonVisual();
        UpdateFilterButtonStyles();
        RefreshHistoryView();
    }

    private void ApplyInitialBounds(RectInt32? savedBounds, RectInt32? defaultAnchorRectPx)
    {
        double scale = GetWindowDpiScale();
        int defaultW = (int)Math.Round(DefaultWidthDip * scale);
        int defaultH = (int)Math.Round(DefaultHeightDip * scale);

        if (savedBounds.HasValue)
        {
            var sb = savedBounds.Value;
            int w = sb.Width >= 360 ? sb.Width : defaultW;
            int h = sb.Height >= 320 ? sb.Height : defaultH;
            if (TryClampToVisibleDisplay(sb.X, sb.Y, w, h, out var safeSaved))
            {
                _appWindow.MoveAndResize(safeSaved);
                return;
            }
        }

        PositionWithinAnchorOrScreen(defaultAnchorRectPx, defaultW, defaultH, scale);
    }

    private void PositionWithinAnchorOrScreen(RectInt32? anchorRectPx, int desiredW, int desiredH, double scale)
    {
        var displayArea = DisplayArea.GetFromWindowId(_ownerWindowId, DisplayAreaFallback.Primary);
        var wa = displayArea.WorkArea;

        int minMarginX = (int)Math.Round(32 * scale);
        int minMarginY = (int)Math.Round(60 * scale);
        int width = Math.Min(desiredW, Math.Max(360, wa.Width - minMarginX));
        int height = Math.Min(desiredH, Math.Max(320, wa.Height - minMarginY));

        int x;
        int y;
        if (anchorRectPx is { Width: > 100, Height: > 100 } anchor)
        {
            x = anchor.X + (anchor.Width - width) / 2;
            int offsetTop = Math.Max((int)Math.Round(24 * scale), (int)Math.Round((anchor.Height - height) * 0.16));
            y = anchor.Y + offsetTop;
        }
        else
        {
            x = wa.X + (wa.Width - width) / 2;
            y = wa.Y + Math.Max((int)Math.Round(24 * scale), (int)Math.Round((wa.Height - height) * 0.16));
        }

        // Keep completely inside the active monitor work area
        x = Math.Clamp(x, wa.X + 8, Math.Max(wa.X + 8, wa.X + wa.Width - width - 8));
        y = Math.Clamp(y, wa.Y + 8, Math.Max(wa.Y + 8, wa.Y + wa.Height - height - 8));

        _appWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private static bool TryClampToVisibleDisplay(int rawX, int rawY, int desiredW, int desiredH, out RectInt32 result)
    {
        result = default;
        try
        {
            var displays = DisplayArea.FindAll();
            if (displays is null || displays.Count == 0)
            {
                return false;
            }

            DisplayArea? bestDisplay = null;
            long bestOverlapArea = 0;

            for (int i = 0; i < displays.Count; i++)
            {
                var d = displays[i];
                var wa = d.WorkArea;
                int interLeft = Math.Max(rawX, wa.X);
                int interTop = Math.Max(rawY, wa.Y);
                int interRight = Math.Min(rawX + desiredW, wa.X + wa.Width);
                int interBottom = Math.Min(rawY + desiredH, wa.Y + wa.Height);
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

            if (bestDisplay is null)
            {
                return false;
            }

            var targetWa = bestDisplay.WorkArea;
            int clampedW = Math.Clamp(desiredW, Math.Min(360, targetWa.Width), targetWa.Width);
            int clampedH = Math.Clamp(desiredH, Math.Min(320, targetWa.Height), targetWa.Height);
            int clampedX = Math.Clamp(rawX, targetWa.X - clampedW + 120, targetWa.X + targetWa.Width - 120);
            int clampedY = Math.Clamp(rawY, targetWa.Y, Math.Max(targetWa.Y, targetWa.Y + targetWa.Height - 80));
            result = new RectInt32(clampedX, clampedY, clampedW, clampedH);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private double GetWindowDpiScale()
    {
        try
        {
            uint dpi = GetDpiForWindow(_windowHandle);
            if (dpi >= 96)
            {
                return dpi / 96.0;
            }
        }
        catch
        {
        }
        return 1.0;
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_isPositionInitialized) return;
        if (!args.DidPositionChange && !args.DidSizeChange) return;

        var pos = sender.Position;
        var size = sender.Size;
        if (size.Width >= 360 && size.Height >= 320)
        {
            BoundsChanged?.Invoke(new RectInt32(pos.X, pos.Y, size.Width, size.Height));
        }
    }

    public void FocusSearchBox()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            HistorySearchBox.Focus(FocusState.Programmatic);
            HistorySearchBox.SelectAll();
        });
    }

    private void ConfigureWindowChrome()
    {
        if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            presenter.IsResizable = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = _isAlwaysOnTop;
        }

        string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icoPath))
        {
            _appWindow.SetIcon(icoPath);
        }

        var handCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        HeaderDragBar.GetType()
            .GetProperty("ProtectedCursor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(HeaderDragBar, handCursor);
    }

    private void ApplyTheme(bool isDark)
    {
        _isDarkMode = isDark;
        RootGrid.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
        ThemeHelper.ApplyWindowChromeTheme(_windowHandle, _appWindow.TitleBar, isDark);
    }

    private void UpdatePinButtonVisual()
    {
        if (_isAlwaysOnTop)
        {
            HistoryPinButton.Background = ThemeHelper.AccentSoftBgBrush(_isDarkMode);
            HistoryPinButton.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
            HistoryPinButton.BorderBrush = ThemeHelper.AccentBlueBrush(_isDarkMode);
            HistoryPinButton.BorderThickness = new Thickness(1);
            HistoryPinIcon.Glyph = "\uE840";
            ToolTipService.SetToolTip(HistoryPinButton, "当前已置顶浮动（点击取消置顶）");
        }
        else
        {
            HistoryPinButton.ClearValue(Control.BackgroundProperty);
            HistoryPinButton.ClearValue(Control.ForegroundProperty);
            HistoryPinButton.ClearValue(Control.BorderBrushProperty);
            HistoryPinButton.BorderThickness = new Thickness(1);
            HistoryPinIcon.Glyph = "\uE77A";
            ToolTipService.SetToolTip(HistoryPinButton, "点击恢复窗口置顶浮动");
        }
    }

    private void HistoryStore_Changed()
    {
        DispatcherQueue.TryEnqueue(RefreshHistoryView);
    }

    private void LookupHistoryWindow_Closed(object sender, WindowEventArgs args)
    {
        _appWindow.Changed -= AppWindow_Changed;
        _historyStore.Changed -= HistoryStore_Changed;
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = null;
    }

    private void RefreshHistoryView()
    {
        var summary = _historyStore.GetSummary();
        string search = HistorySearchBox.Text ?? string.Empty;
        _currentFilteredHistory = _historyStore.Query(search, _minCount, _sortOrder);

        bool isFiltered = !string.IsNullOrWhiteSpace(search) || _minCount > 1;
        HistorySummaryText.Text = isFiltered
            ? $"筛出 {_currentFilteredHistory.Count} / {summary.UniqueWordCount} 词 · 共 {summary.TotalLookupCount} 次"
            : $"{summary.UniqueWordCount} 词 · 共 {summary.TotalLookupCount} 次";

        HistoryClearButton.IsEnabled = summary.UniqueWordCount > 0;
        HistoryCopyButton.IsEnabled = _currentFilteredHistory.Count > 0;

        if (_currentFilteredHistory.Count == 0)
        {
            HistoryListView.ItemsSource = Array.Empty<LookupHistoryItemViewModel>();
            HistoryListView.Visibility = Visibility.Collapsed;
            HistoryEmptyPanel.Visibility = Visibility.Visible;

            if (summary.UniqueWordCount == 0)
            {
                HistoryEmptyTitleText.Text = "暂无查词历史";
                HistoryEmptyHintText.Text = "在 PDF、词典或 AI 界面查词命中后会自动记录到这里，方便统计高频生词并导出制卡。";
            }
            else
            {
                HistoryEmptyTitleText.Text = "没有符合筛选条件的单词";
                HistoryEmptyHintText.Text = "尝试清空搜索词或放宽查词次数筛选条件。";
            }
            return;
        }

        var (highBg, highFg) = ThemeHelper.StatusWarnColors(_isDarkMode);
        var (normalBg, normalFg) = ThemeHelper.StatusInfoColors(_isDarkMode);

        var items = new List<LookupHistoryItemViewModel>(_currentFilteredHistory.Count);
        foreach (var entry in _currentFilteredHistory)
        {
            bool highFreq = entry.Count >= 2;
            var chips = new List<LookupHistoryPageChip>(entry.Pages.Count);
            foreach (int p in entry.Pages)
            {
                chips.Add(new LookupHistoryPageChip(p, $"P.{p}"));
            }

            items.Add(new LookupHistoryItemViewModel
            {
                Word = entry.Word,
                Count = entry.Count,
                CountBadgeText = $"×{entry.Count}",
                CountBadgeBg = highFreq ? highBg : normalBg,
                CountBadgeFg = highFreq ? highFg : normalFg,
                FirstLookedUpText = entry.FirstLookedUpAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                PageChips = chips,
                SourceText = entry.Source ?? string.Empty,
                ContextText = entry.Context ?? string.Empty,
                IsContextExpanded = _expandedContextWords.Contains(entry.Word)
            });
        }

        HistoryEmptyPanel.Visibility = Visibility.Collapsed;
        HistoryListView.Visibility = Visibility.Visible;
        HistoryListView.ItemsSource = items;
    }

    private void UpdateFilterButtonStyles()
    {
        ApplyChipButtonStyle(HistorySortRecentButton, _sortOrder == LookupHistorySortOrder.FirstLookedUpDescending);
        ApplyChipButtonStyle(HistorySortCountButton, _sortOrder == LookupHistorySortOrder.CountDescending);
        ApplyChipButtonStyle(HistoryFilterAllButton, _minCount <= 1);
        ApplyChipButtonStyle(HistoryFilter2PlusButton, _minCount == 2);
        ApplyChipButtonStyle(HistoryFilter3PlusButton, _minCount == 3);
    }

    private void ApplyChipButtonStyle(Button button, bool isActive)
    {
        if (isActive)
        {
            button.Background = ThemeHelper.AccentSoftBgBrush(_isDarkMode);
            button.Foreground = ThemeHelper.AccentSoftFgBrush(_isDarkMode);
            button.BorderBrush = ThemeHelper.AccentBlueBrush(_isDarkMode);
            button.BorderThickness = new Thickness(1);
            button.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }
        else
        {
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.ForegroundProperty);
            button.ClearValue(Control.BorderBrushProperty);
            button.BorderThickness = new Thickness(1);
            button.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private void ShowToast(string message)
    {
        HistoryToastText.Text = message;
        HistoryToastBanner.Visibility = Visibility.Visible;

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
                        HistoryToastBanner.Visibility = Visibility.Collapsed;
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void CopyFilteredHistory(LookupHistoryExportFormat format)
    {
        if (_currentFilteredHistory.Count == 0)
        {
            ShowToast("当前没有可复制的记录");
            return;
        }

        string text = LookupHistoryExporter.Export(_currentFilteredHistory, format);
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);

        string fmtLabel = format switch
        {
            LookupHistoryExportFormat.Csv => "CSV",
            LookupHistoryExportFormat.Markdown => "Markdown",
            _ => "JSON"
        };
        ShowToast($"已复制 {fmtLabel}（{_currentFilteredHistory.Count} 词）");
    }

    private async Task ExportFilteredHistoryAsync(LookupHistoryExportFormat format)
    {
        if (_currentFilteredHistory.Count == 0)
        {
            ShowToast("当前没有可导出的记录");
            return;
        }

        var snapshot = _currentFilteredHistory.Select(e => e.Clone()).ToList();

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"lookup-history-{DateTime.Now:yyyyMMdd-HHmm}"
        };

        switch (format)
        {
            case LookupHistoryExportFormat.Csv:
                picker.FileTypeChoices.Add("CSV 表格文件", new List<string> { ".csv" });
                break;
            case LookupHistoryExportFormat.Markdown:
                picker.FileTypeChoices.Add("Markdown 文件", new List<string> { ".md" });
                break;
            default:
                picker.FileTypeChoices.Add("JSON 文件", new List<string> { ".json" });
                break;
        }

        InitializeWithWindow.Initialize(picker, _windowHandle);
        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        string content = LookupHistoryExporter.Export(snapshot, format);
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == LookupHistoryExportFormat.Csv);
        await File.WriteAllTextAsync(file.Path, content, encoding);
        ShowToast($"已导出至 {Path.GetFileName(file.Path)}（{snapshot.Count} 词）");
    }

    // ---- Keyboard Shortcuts & Header Drag ----

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isModalDialogOpen) return;

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (ctrlDown && e.Key == VirtualKey.H)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (ctrlDown && e.Key == VirtualKey.F)
        {
            e.Handled = true;
            FocusSearchBox();
        }
    }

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

    private void HeaderDragBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (!e.GetCurrentPoint(HeaderDragBar).Properties.IsLeftButtonPressed) return;

        _headerDragPending = true;
        _headerDragStartPt = e.GetCurrentPoint(RootGrid).Position;
        HeaderDragBar.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void HeaderDragBar_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_headerDragPending) return;
        var current = e.GetCurrentPoint(RootGrid).Position;
        double dx = current.X - _headerDragStartPt.X;
        double dy = current.Y - _headerDragStartPt.Y;
        if (dx * dx + dy * dy >= DragThresholdPx * DragThresholdPx)
        {
            _headerDragPending = false;
            HeaderDragBar.ReleasePointerCapture(e.Pointer);
            ReleaseCapture();
            SendMessage(_windowHandle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
            e.Handled = true;
        }
    }

    private void HeaderDragBar_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_headerDragPending)
        {
            _headerDragPending = false;
            HeaderDragBar.ReleasePointerCapture(e.Pointer);
        }
    }

    private void HeaderDragBar_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _headerDragPending = false;
    }

    // ---- UI Event Handlers ----

    private void HistoryPinButton_Click(object sender, RoutedEventArgs e)
    {
        _isAlwaysOnTop = !_isAlwaysOnTop;
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = _isAlwaysOnTop;
        }
        UpdatePinButtonVisual();
    }

    private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshHistoryView();

    private void HistorySortRecentButton_Click(object sender, RoutedEventArgs e)
    {
        _sortOrder = LookupHistorySortOrder.FirstLookedUpDescending;
        UpdateFilterButtonStyles();
        RefreshHistoryView();
    }

    private void HistorySortCountButton_Click(object sender, RoutedEventArgs e)
    {
        _sortOrder = LookupHistorySortOrder.CountDescending;
        UpdateFilterButtonStyles();
        RefreshHistoryView();
    }

    private void HistoryFilterAllButton_Click(object sender, RoutedEventArgs e)
    {
        _minCount = 1;
        UpdateFilterButtonStyles();
        RefreshHistoryView();
    }

    private void HistoryFilter2PlusButton_Click(object sender, RoutedEventArgs e)
    {
        _minCount = 2;
        UpdateFilterButtonStyles();
        RefreshHistoryView();
    }

    private void HistoryFilter3PlusButton_Click(object sender, RoutedEventArgs e)
    {
        _minCount = 3;
        UpdateFilterButtonStyles();
        RefreshHistoryView();
    }

    private void HistoryContextToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is LookupHistoryItemViewModel item)
        {
            bool next = !item.IsContextExpanded;
            item.IsContextExpanded = next;
            if (next)
            {
                _expandedContextWords.Add(item.Word);
            }
            else
            {
                _expandedContextWords.Remove(item.Word);
            }
        }
    }

    private void HistoryWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string word } && !string.IsNullOrWhiteSpace(word))
        {
            WordLookupRequested?.Invoke(word);
        }
    }

    private void HistoryDeleteWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string word } && !string.IsNullOrWhiteSpace(word))
        {
            _historyStore.RemoveWord(word);
        }
    }

    private void HistoryPagePill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int pageNumber } && pageNumber > 0 && PdfPageJumpHandler is not null)
        {
            var (success, message) = PdfPageJumpHandler(pageNumber);
            if (!string.IsNullOrWhiteSpace(message))
            {
                ShowToast(message);
            }
            else if (success)
            {
                ShowToast($"已跳转到 PDF 第 {pageNumber} 页");
            }
        }
    }

    private void HistoryCopyJsonButton_Click(object sender, RoutedEventArgs e)
        => CopyFilteredHistory(LookupHistoryExportFormat.Json);

    private void HistoryCopyMarkdown_Click(object sender, RoutedEventArgs e)
        => CopyFilteredHistory(LookupHistoryExportFormat.Markdown);

    private void HistoryCopyCsv_Click(object sender, RoutedEventArgs e)
        => CopyFilteredHistory(LookupHistoryExportFormat.Csv);

    private async void HistoryExportJson_Click(object sender, RoutedEventArgs e)
        => await ExportFilteredHistoryAsync(LookupHistoryExportFormat.Json);

    private async void HistoryExportCsv_Click(object sender, RoutedEventArgs e)
        => await ExportFilteredHistoryAsync(LookupHistoryExportFormat.Csv);

    private async void HistoryExportMarkdown_Click(object sender, RoutedEventArgs e)
        => await ExportFilteredHistoryAsync(LookupHistoryExportFormat.Markdown);

    private void HistoryOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _historyStore.FlushSave();
            string? path = _historyStore.StoragePath;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true
                });
            }
            else
            {
                Directory.CreateDirectory(App.AppDataDirectory);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{App.AppDataDirectory}\"")
                {
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[LookupHistoryWindow] Open folder failed: {ex.Message}");
        }
    }

    private async void HistoryClearButton_Click(object sender, RoutedEventArgs e)
    {
        var summary = _historyStore.GetSummary();
        if (summary.UniqueWordCount == 0) return;

        var dialog = new ContentDialog
        {
            Title = "清空查词历史",
            Content = $"确定要清空全部 {summary.UniqueWordCount} 个单词（累计 {summary.TotalLookupCount} 次）的查词历史吗？此操作不可撤销。",
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };

        _isModalDialogOpen = true;
        try
        {
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                _historyStore.Clear();
                ShowToast("已清空全部查词历史");
            }
        }
        finally
        {
            _isModalDialogOpen = false;
        }
    }

    private void HistoryCloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
