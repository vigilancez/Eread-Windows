using System.Runtime.InteropServices.WindowsRuntime;
using EreadWindows.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace EreadWindows.Controls;

public sealed partial class PdfPageView : UserControl
{
    private enum DragMode
    {
        None,
        PendingClickOrTextDrag,
        TextStreamDrag,
        AltBoxDrag,
        StartHandleDrag,
        EndHandleDrag
    }

    private const double DragThresholdDip = 5.0;
    private const double HandleRadiusDip = 6.5;
    private const double HandleHitRadiusDip = 18.0;

    private PageDimension _dimension = new(0, 612, 792);
    private double _displayWidthDip = 640;
    private double _displayHeightDip = 828;
    private int _renderedWidthPx;
    private int _renderedGeneration = -1;
    private bool _renderedDarkPage;
    private bool _isDarkPage;
    private CancellationTokenSource? _renderCts;

    private PdfSelectionResult? _activeSelection;
    private bool _showSelectionHandles;

    private DragMode _dragMode = DragMode.None;
    private Point _dragStartDip;
    private Point _dragCurrentDip;
    private int _anchorCharIndex = -1;
    private int _fixedHandleCharIndex = -1;
    private PdfPointPt _fixedHandlePt;
    private bool _dragOperationInFlight;
    private Point? _pendingDragMoveDip;

    public int PageIndex => _dimension.PageIndex;
    public PageDimension Dimension => _dimension;
    public double DisplayWidthDip => _displayWidthDip;
    public double DisplayHeightDip => _displayHeightDip;

    public Func<int, int, bool, CancellationToken, Task<RenderedPageBuffer?>>? RenderPageFunc { get; set; }
    public Func<int, PdfPointPt, CancellationToken, Task<int>>? GetCharIndexFunc { get; set; }
    public Func<int, int, int, bool, CancellationToken, Task<PdfSelectionResult?>>? SelectCharRangeFunc { get; set; }
    public Func<int, int, PdfPointPt, PdfPointPt, bool, CancellationToken, Task<PdfSelectionResult?>>? SelectBetweenBoundariesFunc { get; set; }

    public event Action? InteractionStarted;
    public event Action<int, PdfPointPt>? WordSingleClicked;
    public event Action<int, PdfPointPt>? WordDoubleClicked;
    public event Action<int, PdfRectPt>? RegionSelected;
    public event Action<PdfSelectionResult, bool>? LiveSelectionUpdated;

    public PdfPageView()
    {
        InitializeComponent();
        var iBeam = InputSystemCursor.Create(InputSystemCursorShape.IBeam);
        PageSurface.GetType()
            .GetProperty("ProtectedCursor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(PageSurface, iBeam);
    }

    public void Configure(PageDimension dimension, double displayWidthDip)
    {
        _dimension = dimension;
        PageNumberBadge.Text = (dimension.PageIndex + 1).ToString();
        PlaceholderText.Text = $"第 {dimension.PageIndex + 1} 页";
        UpdateDisplayWidth(displayWidthDip);
    }

    public void UpdateDisplayWidth(double displayWidthDip)
    {
        double clampedWidth = Math.Max(200, displayWidthDip);
        if (Math.Abs(clampedWidth - _displayWidthDip) < 0.25 && PageSurface.Width > 0)
        {
            return;
        }

        _displayWidthDip = clampedWidth;
        _displayHeightDip = _displayWidthDip / Math.Max(0.2, _dimension.AspectRatio);
        PageSurface.Width = _displayWidthDip;
        PageSurface.Height = _displayHeightDip;
        OverlayCanvas.Width = _displayWidthDip;
        OverlayCanvas.Height = _displayHeightDip;

        if (_activeSelection is not null || _dragMode != DragMode.None || OverlayCanvas.Children.Count > 0)
        {
            RedrawOverlay();
        }
    }

    public void SetDarkPageMode(bool darkPage)
    {
        _isDarkPage = darkPage;
        var paperBrush = darkPage
            ? new SolidColorBrush(Color.FromArgb(255, 24, 27, 34))
            : new SolidColorBrush(Colors.White);
        PageCard.Background = paperBrush;
        PageSurface.Background = paperBrush;

        if (_activeSelection is not null || _dragMode != DragMode.None || OverlayCanvas.Children.Count > 0)
        {
            RedrawOverlay();
        }
    }

    public async Task EnsureRenderedAsync(int documentGeneration, double rasterizationScale, bool darkPage = false)
    {
        if (RenderPageFunc is null) return;

        // Quantize target render width to 64px buckets to keep cache hits high during smooth zoom
        int rawPx = (int)Math.Round(_displayWidthDip * Math.Max(1.0, rasterizationScale));
        int quantizedWidth = ((Math.Clamp(rawPx, 320, 3200) + 31) / 64) * 64;

        if (_renderedGeneration == documentGeneration &&
            _renderedWidthPx == quantizedWidth &&
            _renderedDarkPage == darkPage &&
            PageImage.Source is not null)
        {
            return;
        }

        _renderCts?.Cancel();
        _renderCts?.Dispose();
        var cts = new CancellationTokenSource();
        _renderCts = cts;

        try
        {
            var buffer = await RenderPageFunc(_dimension.PageIndex, quantizedWidth, darkPage, cts.Token);
            if (cts.Token.IsCancellationRequested || buffer is null)
            {
                return;
            }

            var wb = new WriteableBitmap(buffer.WidthPx, buffer.HeightPx);
            using (var stream = wb.PixelBuffer.AsStream())
            {
                stream.Write(buffer.BgraBytes, 0, buffer.BgraBytes.Length);
            }
            wb.Invalidate();

            PageImage.Source = wb;
            PlaceholderText.Visibility = Visibility.Collapsed;
            _renderedWidthPx = quantizedWidth;
            _renderedGeneration = documentGeneration;
            _renderedDarkPage = darkPage;
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer zoom/scroll render
        }
        catch
        {
            // Ignore transient render errors
        }
    }

    public void ReleaseBitmap()
    {
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = null;
        PageImage.Source = null;
        _renderedWidthPx = 0;
        PlaceholderText.Visibility = Visibility.Visible;
    }

    public void SetSelection(PdfSelectionResult? selection, bool showHandles)
    {
        _activeSelection = selection;
        _showSelectionHandles = showHandles;
        RedrawOverlay();
    }

    public Rect GetSelectionBoundsInPageDip(PdfSelectionResult selection)
    {
        if (selection.HighlightBoundsPt.Count == 0)
        {
            return new Rect(_displayWidthDip * 0.5, _displayHeightDip * 0.5, 1, 1);
        }

        double scaleX = _displayWidthDip / Math.Max(1.0, _dimension.WidthPt);
        double scaleY = _displayHeightDip / Math.Max(1.0, _dimension.HeightPt);

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var r in selection.HighlightBoundsPt)
        {
            minX = Math.Min(minX, r.Left * scaleX);
            minY = Math.Min(minY, r.Top * scaleY);
            maxX = Math.Max(maxX, r.Right * scaleX);
            maxY = Math.Max(maxY, r.Bottom * scaleY);
        }

        return new Rect(
            Math.Clamp(minX, 0, _displayWidthDip),
            Math.Clamp(minY, 0, _displayHeightDip),
            Math.Max(2, maxX - minX),
            Math.Max(2, maxY - minY));
    }

    private PdfPointPt DipToPagePt(Point dip)
    {
        double x = Math.Clamp(dip.X, 0, _displayWidthDip) / Math.Max(1.0, _displayWidthDip) * _dimension.WidthPt;
        double y = Math.Clamp(dip.Y, 0, _displayHeightDip) / Math.Max(1.0, _displayHeightDip) * _dimension.HeightPt;
        return new PdfPointPt(x, y);
    }

    private static bool IsAltPressed()
    {
        var state = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu);
        return (state & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
    }

    private async void PageSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(PageSurface);
        if (!pt.Properties.IsLeftButtonPressed)
        {
            return;
        }

        InteractionStarted?.Invoke();

        Point pos = pt.Position;
        _dragStartDip = pos;
        _dragCurrentDip = pos;
        _anchorCharIndex = -1;
        _pendingDragMoveDip = null;

        // 1. Check if grabbing start/end fine-tune handle
        if (_showSelectionHandles &&
            _activeSelection is not null &&
            !_activeSelection.IsWord &&
            _activeSelection.HighlightBoundsPt.Count > 0)
        {
            double scaleX = _displayWidthDip / Math.Max(1.0, _dimension.WidthPt);
            double scaleY = _displayHeightDip / Math.Max(1.0, _dimension.HeightPt);
            var firstPt = _activeSelection.HighlightBoundsPt[0];
            var lastPt = _activeSelection.HighlightBoundsPt[^1];

            var startCenter = GetHandleCenter(
                Math.Clamp(firstPt.Left * scaleX, 0, _displayWidthDip),
                Math.Clamp(firstPt.Bottom * scaleY, 0, _displayHeightDip),
                HandleRadiusDip,
                isStart: true);
            var endCenter = GetHandleCenter(
                Math.Clamp(lastPt.Right * scaleX, 0, _displayWidthDip),
                Math.Clamp(lastPt.Bottom * scaleY, 0, _displayHeightDip),
                HandleRadiusDip,
                isStart: false);

            double distStart = double.Hypot(pos.X - startCenter.X, pos.Y - startCenter.Y);
            double distEnd = double.Hypot(pos.X - endCenter.X, pos.Y - endCenter.Y);

            if (distStart <= HandleHitRadiusDip || distEnd <= HandleHitRadiusDip)
            {
                if (distStart <= distEnd)
                {
                    _dragMode = DragMode.StartHandleDrag;
                    _fixedHandleCharIndex = _activeSelection.StopCharIndex;
                    _fixedHandlePt = new PdfPointPt(lastPt.Right, (lastPt.Top + lastPt.Bottom) * 0.5);
                }
                else
                {
                    _dragMode = DragMode.EndHandleDrag;
                    _fixedHandleCharIndex = _activeSelection.StartCharIndex;
                    _fixedHandlePt = new PdfPointPt(firstPt.Left, (firstPt.Top + firstPt.Bottom) * 0.5);
                }

                PageSurface.CapturePointer(e.Pointer);
                e.Handled = true;
                return;
            }
        }

        // 2. Alt + Left Drag -> Rectangular region box selection
        if (IsAltPressed())
        {
            _dragMode = DragMode.AltBoxDrag;
            PageSurface.CapturePointer(e.Pointer);
            RedrawOverlay();
            e.Handled = true;
            return;
        }

        // 3. Normal Left Click or Streaming Text Drag
        _dragMode = DragMode.PendingClickOrTextDrag;
        PageSurface.CapturePointer(e.Pointer);
        e.Handled = true;

        if (GetCharIndexFunc is not null)
        {
            try
            {
                var startPt = DipToPagePt(pos);
                _anchorCharIndex = await GetCharIndexFunc(_dimension.PageIndex, startPt, CancellationToken.None);
            }
            catch
            {
                _anchorCharIndex = -1;
            }
        }
    }

    private void PageSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragMode == DragMode.None)
        {
            return;
        }

        Point pos = e.GetCurrentPoint(PageSurface).Position;
        pos = new Point(
            Math.Clamp(pos.X, 0, _displayWidthDip),
            Math.Clamp(pos.Y, 0, _displayHeightDip));
        _dragCurrentDip = pos;

        if (_dragMode == DragMode.AltBoxDrag)
        {
            RedrawOverlay();
            e.Handled = true;
            return;
        }

        if (_dragMode == DragMode.PendingClickOrTextDrag)
        {
            double dist = double.Hypot(pos.X - _dragStartDip.X, pos.Y - _dragStartDip.Y);
            if (dist < DragThresholdDip)
            {
                return;
            }
            _dragMode = DragMode.TextStreamDrag;
        }

        if (_dragMode is DragMode.TextStreamDrag or DragMode.StartHandleDrag or DragMode.EndHandleDrag)
        {
            ScheduleLatestWinsDragUpdate(pos);
            e.Handled = true;
        }
    }

    private void ScheduleLatestWinsDragUpdate(Point posDip)
    {
        _pendingDragMoveDip = posDip;
        if (_dragOperationInFlight)
        {
            return;
        }

        _ = ProcessDragQueueAsync();
    }

    private async Task ProcessDragQueueAsync()
    {
        _dragOperationInFlight = true;
        try
        {
            while (_pendingDragMoveDip.HasValue && _dragMode != DragMode.None)
            {
                Point targetDip = _pendingDragMoveDip.Value;
                _pendingDragMoveDip = null;

                var movingPt = DipToPagePt(targetDip);
                PdfSelectionResult? result = null;

                if (_dragMode == DragMode.TextStreamDrag)
                {
                    if (_anchorCharIndex < 0 && GetCharIndexFunc is not null)
                    {
                        _anchorCharIndex = await GetCharIndexFunc(_dimension.PageIndex, DipToPagePt(_dragStartDip), CancellationToken.None);
                    }

                    if (_anchorCharIndex >= 0 && GetCharIndexFunc is not null && SelectCharRangeFunc is not null)
                    {
                        int curChar = await GetCharIndexFunc(_dimension.PageIndex, movingPt, CancellationToken.None);
                        if (curChar >= 0)
                        {
                            result = await SelectCharRangeFunc(_dimension.PageIndex, _anchorCharIndex, curChar, false, CancellationToken.None);
                        }
                    }
                }
                else if (_dragMode is DragMode.StartHandleDrag or DragMode.EndHandleDrag && SelectBetweenBoundariesFunc is not null)
                {
                    result = await SelectBetweenBoundariesFunc(
                        _dimension.PageIndex,
                        _fixedHandleCharIndex,
                        _fixedHandlePt,
                        movingPt,
                        false,
                        CancellationToken.None);
                }

                if (result is not null && _dragMode != DragMode.None)
                {
                    _activeSelection = result;
                    RedrawOverlay();
                    LiveSelectionUpdated?.Invoke(result, false);
                }
            }
        }
        finally
        {
            _dragOperationInFlight = false;
        }
    }

    private async void PageSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragMode == DragMode.None)
        {
            return;
        }

        var finishedMode = _dragMode;
        Point endPos = e.GetCurrentPoint(PageSurface).Position;
        endPos = new Point(
            Math.Clamp(endPos.X, 0, _displayWidthDip),
            Math.Clamp(endPos.Y, 0, _displayHeightDip));

        _dragMode = DragMode.None;
        _pendingDragMoveDip = null;
        PageSurface.ReleasePointerCapture(e.Pointer);
        e.Handled = true;

        if (finishedMode == DragMode.PendingClickOrTextDrag)
        {
            WordSingleClicked?.Invoke(_dimension.PageIndex, DipToPagePt(_dragStartDip));
            return;
        }

        if (finishedMode == DragMode.AltBoxDrag)
        {
            RedrawOverlay();
            var p1 = DipToPagePt(_dragStartDip);
            var p2 = DipToPagePt(endPos);
            var box = new PdfRectPt(
                Math.Min(p1.X, p2.X),
                Math.Min(p1.Y, p2.Y),
                Math.Max(p1.X, p2.X),
                Math.Max(p1.Y, p2.Y));
            RegionSelected?.Invoke(_dimension.PageIndex, box);
            return;
        }

        if (finishedMode == DragMode.TextStreamDrag)
        {
            if (_anchorCharIndex >= 0 && GetCharIndexFunc is not null && SelectCharRangeFunc is not null)
            {
                int curChar = await GetCharIndexFunc(_dimension.PageIndex, DipToPagePt(endPos), CancellationToken.None);
                if (curChar >= 0)
                {
                    var finalSel = await SelectCharRangeFunc(_dimension.PageIndex, _anchorCharIndex, curChar, true, CancellationToken.None);
                    if (finalSel is not null)
                    {
                        _activeSelection = finalSel;
                        _showSelectionHandles = true;
                        RedrawOverlay();
                        LiveSelectionUpdated?.Invoke(finalSel, true);
                    }
                }
            }
            return;
        }

        if (finishedMode is DragMode.StartHandleDrag or DragMode.EndHandleDrag && SelectBetweenBoundariesFunc is not null)
        {
            var finalSel = await SelectBetweenBoundariesFunc(
                _dimension.PageIndex,
                _fixedHandleCharIndex,
                _fixedHandlePt,
                DipToPagePt(endPos),
                true,
                CancellationToken.None);
            if (finalSel is not null)
            {
                _activeSelection = finalSel;
                _showSelectionHandles = true;
                RedrawOverlay();
                LiveSelectionUpdated?.Invoke(finalSel, true);
            }
        }
    }

    private void PageSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_dragMode != DragMode.None)
        {
            _dragMode = DragMode.None;
            _pendingDragMoveDip = null;
            RedrawOverlay();
        }
    }

    private void PageSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        Point pos = e.GetPosition(PageSurface);
        WordDoubleClicked?.Invoke(_dimension.PageIndex, DipToPagePt(pos));
        e.Handled = true;
    }

    private void RedrawOverlay()
    {
        OverlayCanvas.Children.Clear();

        double scaleX = _displayWidthDip / Math.Max(1.0, _dimension.WidthPt);
        double scaleY = _displayHeightDip / Math.Max(1.0, _dimension.HeightPt);

        // 1. Draw active text selection highlight rectangles
        if (_activeSelection is not null && _activeSelection.HighlightBoundsPt.Count > 0)
        {
            var fillBrush = _activeSelection.IsWord
                ? new SolidColorBrush(_isDarkPage
                    ? Color.FromArgb(0x5C, 0xFB, 0xBF, 0x24)
                    : Color.FromArgb(0x66, 0xF5, 0x9E, 0x0B)) // Warm amber
                : new SolidColorBrush(_isDarkPage
                    ? Color.FromArgb(0x55, 0x60, 0xA5, 0xFA)
                    : Color.FromArgb(0x40, 0x25, 0x63, 0xEB)); // Crisp translucent blue
            var borderBrush = _activeSelection.IsWord
                ? new SolidColorBrush(_isDarkPage
                    ? Color.FromArgb(0xCC, 0xFB, 0xBF, 0x24)
                    : Color.FromArgb(0xB8, 0xD9, 0x77, 0x06))
                : new SolidColorBrush(_isDarkPage
                    ? Color.FromArgb(0xB8, 0x60, 0xA5, 0xFA)
                    : Color.FromArgb(0x99, 0x25, 0x63, 0xEB));

            foreach (var r in _activeSelection.HighlightBoundsPt)
            {
                double left = Math.Clamp(r.Left * scaleX, 0, _displayWidthDip);
                double top = Math.Clamp(r.Top * scaleY, 0, _displayHeightDip);
                double right = Math.Clamp(r.Right * scaleX, 0, _displayWidthDip);
                double bottom = Math.Clamp(r.Bottom * scaleY, 0, _displayHeightDip);

                var rect = new Rectangle
                {
                    Width = Math.Max(2, right - left),
                    Height = Math.Max(2, bottom - top),
                    RadiusX = 2.5,
                    RadiusY = 2.5,
                    Fill = fillBrush,
                    Stroke = borderBrush,
                    StrokeThickness = _activeSelection.IsWord ? 1.2 : 0.8
                };
                Canvas.SetLeft(rect, left);
                Canvas.SetTop(rect, top);
                OverlayCanvas.Children.Add(rect);
            }

            // 2. Draw Start & End selection fine-tune handles
            if (_showSelectionHandles && !_activeSelection.IsWord && _dragMode != DragMode.AltBoxDrag)
            {
                var firstPt = _activeSelection.HighlightBoundsPt[0];
                var lastPt = _activeSelection.HighlightBoundsPt[^1];

                DrawSelectionHandle(
                    tipX: Math.Clamp(firstPt.Left * scaleX, 0, _displayWidthDip),
                    lineTopY: Math.Clamp(firstPt.Top * scaleY, 0, _displayHeightDip),
                    lineBottomY: Math.Clamp(firstPt.Bottom * scaleY, 0, _displayHeightDip),
                    isStart: true,
                    highlighted: _dragMode == DragMode.StartHandleDrag);

                DrawSelectionHandle(
                    tipX: Math.Clamp(lastPt.Right * scaleX, 0, _displayWidthDip),
                    lineTopY: Math.Clamp(lastPt.Top * scaleY, 0, _displayHeightDip),
                    lineBottomY: Math.Clamp(lastPt.Bottom * scaleY, 0, _displayHeightDip),
                    isStart: false,
                    highlighted: _dragMode == DragMode.EndHandleDrag);
            }
        }

        // 3. Draw live Alt-box dashed rectangle
        if (_dragMode == DragMode.AltBoxDrag)
        {
            double left = Math.Min(_dragStartDip.X, _dragCurrentDip.X);
            double top = Math.Min(_dragStartDip.Y, _dragCurrentDip.Y);
            double width = Math.Abs(_dragCurrentDip.X - _dragStartDip.X);
            double height = Math.Abs(_dragCurrentDip.Y - _dragStartDip.Y);

            var box = new Rectangle
            {
                Width = Math.Max(1, width),
                Height = Math.Max(1, height),
                Fill = new SolidColorBrush(Color.FromArgb(0x28, 0x25, 0x63, 0xEB)),
                Stroke = new SolidColorBrush(Color.FromArgb(0xFF, 0x25, 0x63, 0xEB)),
                StrokeThickness = 1.8,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            Canvas.SetLeft(box, left);
            Canvas.SetTop(box, top);
            OverlayCanvas.Children.Add(box);
        }
    }

    private Point GetHandleCenter(double tipX, double lineBottomY, double radius, bool isStart)
    {
        double rawX = isStart ? tipX - radius * 0.5 : tipX + radius * 0.5;
        double rawY = lineBottomY + radius;
        return new Point(
            Math.Clamp(rawX, radius + 1, Math.Max(radius + 1, _displayWidthDip - radius - 1)),
            Math.Clamp(rawY, radius + 1, Math.Max(radius + 1, _displayHeightDip - radius - 1)));
    }

    private void DrawSelectionHandle(double tipX, double lineTopY, double lineBottomY, bool isStart, bool highlighted)
    {
        var color = highlighted
            ? Color.FromArgb(0xFF, 0x1D, 0x4E, 0xD8)
            : Color.FromArgb(0xFF, 0x25, 0x63, 0xEB);
        var brush = new SolidColorBrush(color);

        var caret = new Line
        {
            X1 = tipX,
            Y1 = lineTopY,
            X2 = tipX,
            Y2 = lineBottomY,
            Stroke = brush,
            StrokeThickness = 2.0
        };
        OverlayCanvas.Children.Add(caret);

        double r = highlighted ? HandleRadiusDip * 1.15 : HandleRadiusDip;
        Point center = GetHandleCenter(tipX, lineBottomY, r, isStart);

        var knob = new Ellipse
        {
            Width = r * 2,
            Height = r * 2,
            Fill = brush,
            Stroke = new SolidColorBrush(Colors.White),
            StrokeThickness = 1.6
        };
        Canvas.SetLeft(knob, center.X - r);
        Canvas.SetTop(knob, center.Y - r);
        OverlayCanvas.Children.Add(knob);
    }
}
