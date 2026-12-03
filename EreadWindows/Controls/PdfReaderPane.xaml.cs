using EreadWindows.Core.Ai;
using EreadWindows.Core.Documents;
using EreadWindows.Core.Models;
using EreadWindows.Core.Pdf;
using EreadWindows.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace EreadWindows.Controls;

public sealed partial class PdfReaderPane : UserControl
{
    private const int PreloadBufferPages = 2;
    private const int KeepAliveDistancePages = 8;

    private readonly record struct ScrollAnchor(int PageIndex, double FractionWithinPage);

    private readonly PdfiumDocumentController _controller = new();
    private readonly List<PdfPageView> _pageViews = new();

    private double _zoomFactor = 1.0;
    private double _lastAppliedPageWidthDip;
    private int _currentPageIndex;
    private ScrollAnchor? _lastUserAnchor;
    private bool _isRestoringAnchor;
    private int _anchorRestoreSeq;
    private bool _immediateNextResize;
    private bool _pdfDarkMode;
    private bool _isAppDarkMode;
    private PdfSelectionResult? _activeSelection;
    private CancellationTokenSource? _sizeReflowDebounceCts;
    private CancellationTokenSource? _zoomRenderDebounceCts;
    private CancellationTokenSource? _toastCts;
    private bool _renderLoopRunning;
    private bool _renderLoopPending;
    private long _renderPassSeq;
    private (int PageIndex, int StartChar, int StopChar, long TickMs) _lastWordLookupDispatch = (-1, -1, -1, 0);

    public WordLookupGesture LookupGesture { get; set; } = WordLookupGesture.SingleClickSelectDoubleClickLookup;
    public double ZoomFactor => _zoomFactor;
    public int CurrentPageIndex => _currentPageIndex;
    public int PageCount => _controller.PageCount;
    public string? CurrentFilePath => _controller.CurrentFilePath;
    public bool HasDocument => _pageViews.Count > 0;
    public bool HasActiveSelection => _activeSelection is not null;
    public bool PdfDarkMode => _pdfDarkMode;
    public bool AutoShowSelectionMenu { get; private set; } = true;

    public event Action? OpenFileRequested;
    public event Action? OpenClipboardRequested;
    public event Action? OpenWebRequested;
    public event Action<string>? FileDropped;
    public event Action<PdfOpenResult>? DocumentOpened;
    public event Action<int>? VisiblePageChanged;
    public event Action<double>? ZoomChanged;
    public event Action<bool>? PdfDarkModeChanged;
    public event Action<string, int, string>? DictLookupRequested;
    public event Action<string>? LiteralTranslateRequested;
    public event Action<string>? WhyTranslateRequested;
    public event Action<string, string>? ContextTranslateRequested;
    public event Action<string, string>? WordDeepAnalysisRequested;
    public event Action<string>? ReadAloudRequested;

    public PdfReaderPane()
    {
        InitializeComponent();
    }

    public async Task<bool> OpenPdfAsync(
        string filePath,
        int initialPageIndex = 0,
        double initialZoom = 1.0,
        double initialPageFraction = 0.0)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ShowToast("PDF 文件不存在或已被移动");
            return false;
        }

        ClearSelection();
        LoadingOverlay.Visibility = Visibility.Visible;
        LoadingMessageText.Text = $"正在加载 {Path.GetFileName(filePath)}…";

        try
        {
            var openResult = await _controller.OpenAsync(filePath);
            _zoomFactor = Math.Clamp(initialZoom, 0.50, 3.00);
            RebuildPageViews(openResult);

            EmptyStateCard.Visibility = Visibility.Collapsed;
            PdfScrollViewer.Visibility = Visibility.Visible;

            int targetPage = Math.Clamp(initialPageIndex, 0, Math.Max(0, openResult.PageCount - 1));
            double targetFraction = Math.Clamp(initialPageFraction, 0.0, 1.0);
            var targetAnchor = new ScrollAnchor(targetPage, targetFraction);
            _currentPageIndex = targetPage;
            _lastUserAnchor = targetAnchor;

            DocumentOpened?.Invoke(openResult);

            // Wait one layout pass before scrolling & rendering visible pages
            _isRestoringAnchor = true;
            int openSeq = ++_anchorRestoreSeq;
            DispatcherQueue.TryEnqueue(async () =>
            {
                PdfScrollViewer.UpdateLayout();
                double targetW = ComputeTargetPageWidthDip();
                if (Math.Abs(targetW - _lastAppliedPageWidthDip) >= 0.5)
                {
                    ApplyPageWidths(targetW);
                    PdfScrollViewer.UpdateLayout();
                }
                if (targetPage > 0 || targetFraction > 0.005)
                {
                    double yOffset = ComputeOffsetForAnchor(targetAnchor);
                    double maxOffset = Math.Max(0, PdfScrollViewer.ScrollableHeight);
                    PdfScrollViewer.ChangeView(null, Math.Clamp(yOffset, 0, maxOffset), null, disableAnimation: true);
                }
                else
                {
                    PdfScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
                }
                if (openSeq == _anchorRestoreSeq)
                {
                    _isRestoringAnchor = false;
                }
                await RefreshVisiblePagesAsync();
            });

            return true;
        }
        catch (Exception ex)
        {
            ShowToast($"打开 PDF 失败：{ex.Message}");
            return false;
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    public void PreviousPage()
    {
        if (_currentPageIndex > 0) ScrollToPage(_currentPageIndex - 1);
    }

    public void NextPage()
    {
        if (_currentPageIndex + 1 < _pageViews.Count) ScrollToPage(_currentPageIndex + 1);
    }

    public void AdjustZoom(double delta)
    {
        SetZoomFactor(_zoomFactor + delta);
    }

    public void SetZoomFactor(double newZoom)
    {
        if (_pageViews.Count == 0) return;

        double clamped = Math.Clamp(Math.Round(newZoom, 2), 0.50, 3.00);
        if (Math.Abs(clamped - _zoomFactor) < 0.005) return;

        _zoomFactor = clamped;
        ZoomChanged?.Invoke(_zoomFactor);

        ResizePagesPreservingAnchor(ComputeTargetPageWidthDip());
    }

    public void ScrollToPage(int pageIndex, bool disableAnimation = false)
    {
        if (_pageViews.Count == 0) return;
        int clamped = Math.Clamp(pageIndex, 0, _pageViews.Count - 1);

        var anchor = new ScrollAnchor(clamped, 0.0);
        _lastUserAnchor = anchor;
        double yOffset = ComputeOffsetForAnchor(anchor);

        _currentPageIndex = clamped;
        PdfScrollViewer.ChangeView(null, yOffset, null, disableAnimation);
        VisiblePageChanged?.Invoke(clamped);
    }

    public void ClearSelection()
    {
        if (_activeSelection is not null)
        {
            int prevPage = _activeSelection.PageIndex;
            _activeSelection = null;
            if (prevPage >= 0 && prevPage < _pageViews.Count)
            {
                _pageViews[prevPage].SetSelection(null, false);
            }
        }
        SelectionActionCard.Visibility = Visibility.Collapsed;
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

    public void FocusReader()
    {
        Focus(FocusState.Programmatic);
    }

    public void UpdateActionShortcutHints(PdfActionShortcutSettings shortcuts)
    {
        SelectionActionCard.UpdateShortcutTooltips(shortcuts);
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

    public void RequestImmediateNextResize()
    {
        _immediateNextResize = true;
    }

    public void SetAppTheme(bool isAppDarkMode)
    {
        _isAppDarkMode = isAppDarkMode;
    }

    public void SetDarkMode(bool pdfDarkMode)
    {
        bool changed = _pdfDarkMode != pdfDarkMode;
        _pdfDarkMode = pdfDarkMode;

        if (!changed)
        {
            return;
        }

        foreach (var pv in _pageViews)
        {
            pv.SetDarkPageMode(pdfDarkMode);
        }

        if (_pageViews.Count > 0)
        {
            _ = RefreshVisiblePagesAsync();
        }
    }

    public void ToggleDarkMode()
    {
        bool next = !_pdfDarkMode;
        SetDarkMode(next);
        PdfDarkModeChanged?.Invoke(next);
    }

    public (int PageIndex, double FractionWithinPage) GetCurrentScrollAnchor()
    {
        if (_pageViews.Count == 0)
        {
            return (0, 0.0);
        }

        var anchor = CaptureScrollAnchor();
        return (anchor.PageIndex, anchor.FractionWithinPage);
    }

    public async Task CloseDocumentAsync()
    {
        ClearSelection();
        _sizeReflowDebounceCts?.Cancel();
        _zoomRenderDebounceCts?.Cancel();
        _anchorRestoreSeq++;
        _isRestoringAnchor = false;
        _renderPassSeq++;
        _renderLoopPending = false;

        foreach (var pv in _pageViews)
        {
            pv.ReleaseBitmap();
        }
        _pageViews.Clear();
        PagesPanel.Children.Clear();
        _currentPageIndex = 0;
        _lastUserAnchor = null;

        await _controller.CloseAsync();

        PdfScrollViewer.Visibility = Visibility.Collapsed;
        EmptyStateCard.Visibility = Visibility.Visible;
    }

    public void DisposeDocument()
    {
        _sizeReflowDebounceCts?.Cancel();
        _sizeReflowDebounceCts?.Dispose();
        _zoomRenderDebounceCts?.Cancel();
        _zoomRenderDebounceCts?.Dispose();
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        foreach (var pv in _pageViews)
        {
            pv.ReleaseBitmap();
        }
        _pageViews.Clear();
        PagesPanel.Children.Clear();
        _controller.Dispose();
    }

    private void RebuildPageViews(PdfOpenResult openResult)
    {
        foreach (var old in _pageViews)
        {
            old.ReleaseBitmap();
        }
        _pageViews.Clear();
        PagesPanel.Children.Clear();

        double pageWidth = ComputeTargetPageWidthDip();
        _lastAppliedPageWidthDip = pageWidth;

        foreach (var dim in openResult.PageDimensions)
        {
            var pageView = new PdfPageView();
            pageView.Configure(dim, pageWidth);
            pageView.SetDarkPageMode(_pdfDarkMode);
            pageView.RenderPageFunc = (idx, widthPx, darkMode, ct) => _controller.RenderPageAsync(idx, widthPx, darkMode, ct);
            pageView.GetCharIndexFunc = (idx, pt, ct) => _controller.GetCharIndexAtAsync(idx, pt, 10.0, ct);
            pageView.SelectCharRangeFunc = (idx, s, e, ctx, ct) => _controller.SelectCharRangeAsync(idx, s, e, ctx, ct);
            pageView.SelectBetweenBoundariesFunc = (idx, fixIdx, fixPt, movPt, ctx, ct) =>
                _controller.SelectBetweenBoundariesAsync(idx, fixIdx, fixPt, movPt, ctx, ct);

            pageView.InteractionStarted += FocusReader;
            pageView.WordSingleClicked += PageView_WordSingleClicked;
            pageView.WordDoubleClicked += PageView_WordDoubleClicked;
            pageView.RegionSelected += PageView_RegionSelected;
            pageView.LiveSelectionUpdated += PageView_LiveSelectionUpdated;

            _pageViews.Add(pageView);
            PagesPanel.Children.Add(pageView);
        }
    }

    private double ComputeTargetPageWidthDip(double? explicitViewportWidth = null)
    {
        double viewportW = explicitViewportWidth is > 80
            ? explicitViewportWidth.Value
            : (PdfScrollViewer.ViewportWidth > 80
                ? PdfScrollViewer.ViewportWidth
                : (ViewportGrid.ActualWidth > 80 ? ViewportGrid.ActualWidth : 680));
        double baseWidth = Math.Max(280, viewportW - 36);
        return baseWidth * _zoomFactor;
    }

    private void ApplyPageWidths(double targetWidthDip)
    {
        _lastAppliedPageWidthDip = targetWidthDip;
        foreach (var pv in _pageViews)
        {
            pv.UpdateDisplayWidth(targetWidthDip);
        }
    }

    private ScrollAnchor CaptureScrollAnchor()
    {
        if (_pageViews.Count == 0)
        {
            return new ScrollAnchor(0, 0.0);
        }

        double viewTop = Math.Max(0, PdfScrollViewer.VerticalOffset);
        double y = 12.0;
        for (int i = 0; i < _pageViews.Count; i++)
        {
            double pageH = Math.Max(1.0, _pageViews[i].DisplayHeightDip + 2);
            double pageBottom = y + pageH;
            double nextTop = pageBottom + PagesPanel.Spacing;
            if (viewTop < nextTop || i == _pageViews.Count - 1)
            {
                double fraction = Math.Clamp((viewTop - y) / pageH, 0.0, 1.0);
                return new ScrollAnchor(i, fraction);
            }
            y = nextTop;
        }

        return new ScrollAnchor(_pageViews.Count - 1, 0.0);
    }

    private double ComputeOffsetForAnchor(ScrollAnchor anchor)
    {
        if (_pageViews.Count == 0) return 0;
        int pageIdx = Math.Clamp(anchor.PageIndex, 0, _pageViews.Count - 1);

        double y = 12.0;
        for (int i = 0; i < pageIdx; i++)
        {
            y += _pageViews[i].DisplayHeightDip + PagesPanel.Spacing + 2;
        }

        double pageH = _pageViews[pageIdx].DisplayHeightDip + 2;
        return Math.Max(0, y + Math.Clamp(anchor.FractionWithinPage, 0.0, 1.0) * pageH);
    }

    private void ResizePagesPreservingAnchor(double targetWidthDip)
    {
        var anchor = _lastUserAnchor ?? CaptureScrollAnchor();
        _lastUserAnchor = anchor;
        _isRestoringAnchor = true;
        int seq = ++_anchorRestoreSeq;

        ApplyPageWidths(targetWidthDip);
        PdfScrollViewer.UpdateLayout();

        double targetOffset = ComputeOffsetForAnchor(anchor);
        double maxOffset = Math.Max(0, PdfScrollViewer.ScrollableHeight);
        PdfScrollViewer.ChangeView(null, Math.Clamp(targetOffset, 0, maxOffset), null, disableAnimation: true);
        RepositionActionCard();

        // Confirm once after ScrollViewer finishes async extent update, then release restore guard
        DispatcherQueue.TryEnqueue(() =>
        {
            if (seq != _anchorRestoreSeq) return;

            PdfScrollViewer.UpdateLayout();
            double settledOffset = ComputeOffsetForAnchor(anchor);
            double settledMax = Math.Max(0, PdfScrollViewer.ScrollableHeight);
            double settledClamped = Math.Clamp(settledOffset, 0, settledMax);
            if (Math.Abs(PdfScrollViewer.VerticalOffset - settledClamped) > 0.5)
            {
                PdfScrollViewer.ChangeView(null, settledClamped, null, disableAnimation: true);
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (seq == _anchorRestoreSeq)
                {
                    _isRestoringAnchor = false;
                    RepositionActionCard();
                }
            });
        });

        ScheduleDebouncedVisibleRender();
    }

    private void ScheduleDebouncedVisibleRender()
    {
        _zoomRenderDebounceCts?.Cancel();
        _zoomRenderDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _zoomRenderDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(90, cts.Token);
                if (!cts.Token.IsCancellationRequested)
                {
                    DispatcherQueue.TryEnqueue(async () => await RefreshVisiblePagesAsync());
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private (int FirstVisible, int LastVisible) ComputeVisiblePageRange()
    {
        double viewTop = PdfScrollViewer.VerticalOffset;
        double viewBottom = viewTop + Math.Max(400, PdfScrollViewer.ViewportHeight);

        int firstVisible = -1;
        int lastVisible = -1;
        double y = 12.0;

        for (int i = 0; i < _pageViews.Count; i++)
        {
            double h = _pageViews[i].DisplayHeightDip + 2;
            double pageBottom = y + h;
            if (pageBottom >= viewTop && y <= viewBottom)
            {
                if (firstVisible < 0) firstVisible = i;
                lastVisible = i;
            }
            y = pageBottom + PagesPanel.Spacing;
        }

        if (firstVisible < 0)
        {
            firstVisible = 0;
            lastVisible = Math.Min(_pageViews.Count - 1, 1);
        }

        return (firstVisible, lastVisible);
    }

    private async Task RefreshVisiblePagesAsync()
    {
        if (_pageViews.Count == 0) return;

        var (initialFirst, _) = ComputeVisiblePageRange();
        if (!_isRestoringAnchor && initialFirst != _currentPageIndex)
        {
            _currentPageIndex = initialFirst;
            VisiblePageChanged?.Invoke(_currentPageIndex);
        }

        _renderPassSeq++;
        _renderLoopPending = true;
        if (_renderLoopRunning)
        {
            return;
        }

        _renderLoopRunning = true;
        try
        {
            while (_renderLoopPending && _pageViews.Count > 0)
            {
                _renderLoopPending = false;
                long passSeq = _renderPassSeq;
                int gen = _controller.DocumentGeneration;
                double rasterScale = XamlRoot?.RasterizationScale ?? 1.0;

                var (firstVisible, lastVisible) = ComputeVisiblePageRange();
                if (!_isRestoringAnchor && firstVisible != _currentPageIndex)
                {
                    _currentPageIndex = firstVisible;
                    VisiblePageChanged?.Invoke(_currentPageIndex);
                }

                // Release distant bitmaps to keep GPU texture footprint compact
                for (int i = 0; i < _pageViews.Count; i++)
                {
                    if (i < firstVisible - KeepAliveDistancePages || i > lastVisible + KeepAliveDistancePages)
                    {
                        _pageViews[i].ReleaseBitmap();
                    }
                }

                // Prioritize visible pages first, then forward/backward preload buffers
                var renderOrder = new List<int>((lastVisible - firstVisible + 1) + PreloadBufferPages * 2);
                for (int i = firstVisible; i <= lastVisible; i++)
                {
                    renderOrder.Add(i);
                }
                for (int d = 1; d <= PreloadBufferPages; d++)
                {
                    int next = lastVisible + d;
                    if (next < _pageViews.Count) renderOrder.Add(next);
                    int prev = firstVisible - d;
                    if (prev >= 0) renderOrder.Add(prev);
                }

                foreach (int pageIdx in renderOrder)
                {
                    if (passSeq != _renderPassSeq || gen != _controller.DocumentGeneration || pageIdx >= _pageViews.Count)
                    {
                        break;
                    }
                    await _pageViews[pageIdx].EnsureRenderedAsync(gen, rasterScale, _pdfDarkMode);
                }
            }
        }
        finally
        {
            _renderLoopRunning = false;
        }
    }

    private void DispatchWordLookup(PdfSelectionResult selection, bool allowRapidRepeat = false)
    {
        string word = GeminiPromptBuilder.CleanTappedWord(selection.SelectedText);
        if (string.IsNullOrWhiteSpace(word))
        {
            return;
        }

        long nowMs = Environment.TickCount64;
        if (!allowRapidRepeat &&
            _lastWordLookupDispatch.PageIndex == selection.PageIndex &&
            _lastWordLookupDispatch.StartChar == selection.StartCharIndex &&
            _lastWordLookupDispatch.StopChar == selection.StopCharIndex &&
            nowMs - _lastWordLookupDispatch.TickMs < 450)
        {
            return;
        }

        _lastWordLookupDispatch = (selection.PageIndex, selection.StartCharIndex, selection.StopCharIndex, nowMs);
        DictLookupRequested?.Invoke(word, selection.PageIndex + 1, selection.ContextText);
    }

    private async void PageView_WordSingleClicked(int pageIndex, PdfPointPt pagePt)
    {
        var previousSelection = _activeSelection;
        var hit = await _controller.SelectWordAtAsync(pageIndex, pagePt);

        if (hit is null)
        {
            ClearSelection();
            return;
        }

        // Check if clicking the exact same already-highlighted word -> immediate lookup!
        bool clickedSameWord = previousSelection is not null &&
            previousSelection.IsWord &&
            previousSelection.PageIndex == hit.PageIndex &&
            previousSelection.StartCharIndex == hit.StartCharIndex &&
            previousSelection.StopCharIndex == hit.StopCharIndex;

        ApplySelection(hit, showHandles: false, showActionCard: true);

        if (clickedSameWord)
        {
            DispatchWordLookup(hit);
        }
    }

    private async void PageView_WordDoubleClicked(int pageIndex, PdfPointPt pagePt)
    {
        var hit = await _controller.SelectWordAtAsync(pageIndex, pagePt);
        if (hit is null)
        {
            ClearSelection();
            return;
        }

        ApplySelection(hit, showHandles: false, showActionCard: true);

        if (LookupGesture == WordLookupGesture.SingleClickSelectDoubleClickLookup)
        {
            DispatchWordLookup(hit);
        }
    }

    private async void PageView_RegionSelected(int pageIndex, PdfRectPt boxPt)
    {
        var sel = await _controller.SelectRegionAsync(pageIndex, boxPt);
        if (sel is null)
        {
            ClearSelection();
            return;
        }

        ApplySelection(sel, showHandles: true, showActionCard: true);
    }

    private void PageView_LiveSelectionUpdated(PdfSelectionResult selection, bool isFinal)
    {
        ApplySelection(selection, showHandles: isFinal, showActionCard: isFinal);
    }

    private void ApplySelection(PdfSelectionResult selection, bool showHandles, bool showActionCard)
    {
        if (_activeSelection is not null && _activeSelection.PageIndex != selection.PageIndex)
        {
            int oldIdx = _activeSelection.PageIndex;
            if (oldIdx >= 0 && oldIdx < _pageViews.Count)
            {
                _pageViews[oldIdx].SetSelection(null, false);
            }
        }

        _activeSelection = selection;
        if (selection.PageIndex >= 0 && selection.PageIndex < _pageViews.Count)
        {
            _pageViews[selection.PageIndex].SetSelection(selection, showHandles);
        }

        if (showActionCard && AutoShowSelectionMenu)
        {
            ShowSelectionActionCard(selection);
        }
        else
        {
            SelectionActionCard.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowSelectionActionCard(PdfSelectionResult selection)
    {
        SelectionActionCard.Prepare(selection.SelectedText, selection.IsWord, ViewportGrid.ActualWidth);
        SelectionActionCard.Visibility = Visibility.Visible;
        SelectionActionCard.UpdateLayout();
        RepositionActionCard();
    }

    private void ViewportGrid_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_activeSelection is null)
        {
            return;
        }

        ShowSelectionActionCard(_activeSelection);
        e.Handled = true;
    }

    private void RepositionActionCard()
    {
        if (_activeSelection is null ||
            SelectionActionCard.Visibility != Visibility.Visible ||
            _activeSelection.PageIndex < 0 ||
            _activeSelection.PageIndex >= _pageViews.Count)
        {
            return;
        }

        var pageView = _pageViews[_activeSelection.PageIndex];
        Rect boundsInPage = pageView.GetSelectionBoundsInPageDip(_activeSelection);

        try
        {
            var transform = pageView.TransformToVisual(ViewportGrid);
            Point topLeftInViewport = transform.TransformPoint(new Point(boundsInPage.Left, boundsInPage.Top));
            Point bottomRightInViewport = transform.TransformPoint(new Point(boundsInPage.Right, boundsInPage.Bottom));

            double vpW = ViewportGrid.ActualWidth;
            double vpH = ViewportGrid.ActualHeight;

            if (vpW <= 0 || vpH <= 0) return;

            SelectionActionCard.UpdateResponsiveLayout(vpW);
            SelectionActionCard.UpdateLayout();
            double cardW = SelectionActionCard.ActualWidth > 0 ? SelectionActionCard.ActualWidth : 340;
            double cardH = SelectionActionCard.ActualHeight > 0 ? SelectionActionCard.ActualHeight : 78;

            double centerX = (topLeftInViewport.X + bottomRightInViewport.X) * 0.5;
            double left = Math.Clamp(centerX - cardW * 0.5, 10, Math.Max(10, vpW - cardW - 10));

            // Prefer above selection; if not enough headroom, place below selection
            double aboveTop = topLeftInViewport.Y - cardH - 10;
            double belowTop = bottomRightInViewport.Y + 14;
            double top = aboveTop >= 8
                ? aboveTop
                : Math.Clamp(belowTop, 8, Math.Max(8, vpH - cardH - 10));

            Canvas.SetLeft(SelectionActionCard, left);
            Canvas.SetTop(SelectionActionCard, top);
        }
        catch
        {
            // Ignore if page is not yet in visual tree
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

    private void OpenPdfButton_Click(object sender, RoutedEventArgs e) => OpenFileRequested?.Invoke();

    private void OpenClipboardButton_Click(object sender, RoutedEventArgs e) => OpenClipboardRequested?.Invoke();

    private void OpenWebButton_Click(object sender, RoutedEventArgs e) => OpenWebRequested?.Invoke();

    private async void PdfScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_isRestoringAnchor)
        {
            RepositionActionCard();
            return;
        }

        _lastUserAnchor = CaptureScrollAnchor();
        RepositionActionCard();
        await RefreshVisiblePagesAsync();
    }

    private void PdfScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_pageViews.Count == 0) return;

        double targetW = ComputeTargetPageWidthDip(e.NewSize.Width);
        if (Math.Abs(targetW - _lastAppliedPageWidthDip) < 0.5)
        {
            RepositionActionCard();
            ScheduleDebouncedVisibleRender();
            return;
        }

        if (_immediateNextResize)
        {
            _immediateNextResize = false;
            _sizeReflowDebounceCts?.Cancel();
            ResizePagesPreservingAnchor(targetW);
            return;
        }

        // Debounce continuous outer-window border drags so PDF pages don't reflow on every pixel
        ScheduleDebouncedSizeReflow(targetW);
    }

    private void ScheduleDebouncedSizeReflow(double targetWidthDip)
    {
        _sizeReflowDebounceCts?.Cancel();
        _sizeReflowDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sizeReflowDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, cts.Token);
                if (!cts.Token.IsCancellationRequested)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!cts.Token.IsCancellationRequested && _pageViews.Count > 0)
                        {
                            ResizePagesPreservingAnchor(targetWidthDip);
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void PdfScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if ((ctrl & CoreVirtualKeyStates.Down) != CoreVirtualKeyStates.Down)
        {
            return;
        }

        int delta = e.GetCurrentPoint(PdfScrollViewer).Properties.MouseWheelDelta;
        AdjustZoom(delta > 0 ? 0.10 : -0.10);
        e.Handled = true;
    }

    private void CardDictLookup_Click() => TriggerDictLookup();

    private void CardLiteralTranslate_Click() => TriggerLiteralTranslate();

    private void CardWhyTranslate_Click() => TriggerWhyTranslate();

    private void CardContextTranslate_Click() => TriggerContextTranslate();

    private void CardAiWordDeep_Click() => TriggerAiWordDeep();

    private void CardReadAloud_Click() => TriggerReadAloud();

    private void CardCopy_Click() => TriggerCopy();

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

    private void DismissSelectionButton_Click() => ClearSelection();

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

        if (supportedFile is null) return;

        FileDropped?.Invoke(supportedFile.Path);
    }
}
