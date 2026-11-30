using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using EreadWindows.Core.Ai;
using EreadWindows.Core.Models;
using PDFiumCore;

namespace EreadWindows.Core.Pdf;

/// <summary>
/// Thread-safe PDFium controller built on PDFiumCore (win-x64).
/// - All FPDF_* calls are strictly serialized through a single SemaphoreSlim(1, 1).
/// - Renders pages to BGRA32 buffers with a byte-budgeted LRU cache (default 192 MB).
/// - Provides exact top-left <-> PDFium bottom-left coordinate conversion via FPDF_DeviceToPage / FPDF_PageToDevice.
/// - Supports point word selection, streaming character-range selection, Alt rectangular box selection,
///   handle boundary adjustment, and automatic surrounding paragraph context extraction.
/// </summary>
public sealed class PdfiumDocumentController : IDisposable
{
    private const int FpdfBitmapBgra = 4;
    private const int FpdfAnnot = 0x01;
    private const int FpdfLcdText = 0x02;
    private const int MaxRenderWidthPx = 3200;
    private const int MaxRenderHeightPx = 4800;
    private const double CoordPrecisionScale = 100.0;

    private static readonly object LibraryInitLock = new();
    private static int s_libraryRefCount;

    private readonly SemaphoreSlim _pdfLock = new(1, 1);
    private readonly long _maxCacheBytes;
    private readonly Dictionary<string, LinkedListNode<(string Key, RenderedPageBuffer Value)>> _cacheMap = new();
    private readonly LinkedList<(string Key, RenderedPageBuffer Value)> _cacheOrder = new();
    private long _currentCacheBytes;

    private readonly Dictionary<int, string> _pageTextCache = new();
    private readonly List<PageDimension> _pageDimensions = new();

    private FpdfDocumentT? _document;
    private FileStream? _mappedFileStream;
    private MemoryMappedFile? _mappedFile;
    private MemoryMappedViewAccessor? _mappedViewAccessor;
    private bool _mappedPointerAcquired;
    private string? _currentFilePath;
    private int _documentGeneration;
    private bool _disposed;

    public PdfiumDocumentController(long maxCacheBytes = 192L * 1024 * 1024)
    {
        _maxCacheBytes = Math.Clamp(maxCacheBytes, 32L * 1024 * 1024, 512L * 1024 * 1024);
        EnsureLibraryInitialized();
    }

    public int DocumentGeneration => _documentGeneration;
    public int PageCount => _pageDimensions.Count;
    public string? CurrentFilePath => _currentFilePath;

    private static void EnsureLibraryInitialized()
    {
        lock (LibraryInitLock)
        {
            if (s_libraryRefCount == 0)
            {
                fpdfview.FPDF_InitLibrary();
            }
            s_libraryRefCount++;
        }
    }

    private static void ReleaseLibraryReference()
    {
        lock (LibraryInitLock)
        {
            if (s_libraryRefCount > 0)
            {
                s_libraryRefCount--;
                if (s_libraryRefCount == 0)
                {
                    fpdfview.FPDF_DestroyLibrary();
                }
            }
        }
    }

    public async Task<PdfOpenResult> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("找不到指定的 PDF 文件", filePath);
        }

        await _pdfLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => OpenLocked(filePath), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    private PdfOpenResult OpenLocked(string filePath)
    {
        CloseLocked();

        FpdfDocumentT? doc = null;
        FileStream? mappedStream = null;
        MemoryMappedFile? mappedFile = null;
        MemoryMappedViewAccessor? mappedAccessor = null;
        bool pointerAcquired = false;

        bool isAsciiPath = filePath.All(c => c < 128);
        if (isAsciiPath)
        {
            doc = fpdfview.FPDF_LoadDocument(filePath, null);
        }

        // Fall back to zero-copy read-only MemoryMappedFile for Unicode/Chinese paths (or if direct path load failed)
        if (doc is null || doc.__Instance == IntPtr.Zero)
        {
            try
            {
                mappedStream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                long fileLen = mappedStream.Length;
                if (fileLen <= 0 || fileLen > int.MaxValue)
                {
                    throw new InvalidOperationException("打开 PDF 失败：文件为空或超过支持的体积上限。");
                }

                mappedFile = MemoryMappedFile.CreateFromFile(
                    mappedStream,
                    mapName: null,
                    capacity: 0,
                    access: MemoryMappedFileAccess.Read,
                    inheritability: HandleInheritability.None,
                    leaveOpen: true);

                mappedAccessor = mappedFile.CreateViewAccessor(0, fileLen, MemoryMappedFileAccess.Read);

                IntPtr basePtr;
                unsafe
                {
                    byte* ptr = null;
                    mappedAccessor.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
                    pointerAcquired = true;
                    basePtr = (IntPtr)(ptr + mappedAccessor.PointerOffset);
                }

                doc = fpdfview.FPDF_LoadMemDocument(basePtr, (int)fileLen, null);
                if (doc is null || doc.__Instance == IntPtr.Zero)
                {
                    throw new InvalidOperationException("打开 PDF 失败：文件可能已损坏或受密码加密保护。");
                }
            }
            catch
            {
                if (pointerAcquired && mappedAccessor is not null)
                {
                    mappedAccessor.SafeMemoryMappedViewHandle.ReleasePointer();
                }
                mappedAccessor?.Dispose();
                mappedFile?.Dispose();
                mappedStream?.Dispose();
                throw;
            }
        }

        _document = doc;
        _mappedFileStream = mappedStream;
        _mappedFile = mappedFile;
        _mappedViewAccessor = mappedAccessor;
        _mappedPointerAcquired = pointerAcquired;
        _currentFilePath = filePath;
        _documentGeneration++;

        int count = fpdfview.FPDF_GetPageCount(doc);
        _pageDimensions.Clear();
        for (int i = 0; i < count; i++)
        {
            double w = 0, h = 0;
            if (fpdfview.FPDF_GetPageSizeByIndex(doc, i, ref w, ref h) == 0 || w <= 0 || h <= 0)
            {
                var page = fpdfview.FPDF_LoadPage(doc, i);
                if (page is not null && page.__Instance != IntPtr.Zero)
                {
                    w = fpdfview.FPDF_GetPageWidth(page);
                    h = fpdfview.FPDF_GetPageHeight(page);
                    fpdfview.FPDF_ClosePage(page);
                }
            }

            if (w <= 0) w = 612;
            if (h <= 0) h = 792;
            _pageDimensions.Add(new PageDimension(i, w, h));
        }

        return new PdfOpenResult(
            FilePath: filePath,
            Title: Path.GetFileName(filePath),
            PageCount: count,
            PageDimensions: _pageDimensions.ToList());
    }

    public Task<RenderedPageBuffer?> RenderPageAsync(
        int pageIndex,
        int targetWidthPx,
        CancellationToken cancellationToken = default)
        => RenderPageAsync(pageIndex, targetWidthPx, darkMode: false, cancellationToken);

    public async Task<RenderedPageBuffer?> RenderPageAsync(
        int pageIndex,
        int targetWidthPx,
        bool darkMode,
        CancellationToken cancellationToken = default)
    {
        int clampedWidth = Math.Clamp(targetWidthPx, 240, MaxRenderWidthPx);
        string cacheKey = $"{_documentGeneration}_{pageIndex}_{clampedWidth}_{(darkMode ? "d" : "l")}";

        await _pdfLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetCachedBufferLocked(cacheKey, out var cached))
            {
                return cached;
            }

            return await Task.Run(() => RenderPageLocked(pageIndex, clampedWidth, darkMode, cacheKey, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    private RenderedPageBuffer? RenderPageLocked(
        int pageIndex,
        int clampedWidth,
        bool darkMode,
        string cacheKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_document is null || pageIndex < 0 || pageIndex >= _pageDimensions.Count)
        {
            return null;
        }

        if (TryGetCachedBufferLocked(cacheKey, out var cached))
        {
            return cached;
        }

        var page = fpdfview.FPDF_LoadPage(_document, pageIndex);
        if (page is null || page.__Instance == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            double pageW = fpdfview.FPDF_GetPageWidth(page);
            double pageH = fpdfview.FPDF_GetPageHeight(page);
            if (pageW <= 0 || pageH <= 0)
            {
                return null;
            }

            double scale = clampedWidth / pageW;
            int rawHeight = Math.Max(1, (int)Math.Round(pageH * scale));

            int finalWidth;
            int finalHeight;
            if (rawHeight > MaxRenderHeightPx)
            {
                double ratio = (double)MaxRenderHeightPx / rawHeight;
                finalHeight = MaxRenderHeightPx;
                finalWidth = Math.Max(1, (int)Math.Round(clampedWidth * ratio));
            }
            else
            {
                finalWidth = clampedWidth;
                finalHeight = rawHeight;
            }

            int stride = finalWidth * 4;
            byte[] pixels = new byte[stride * finalHeight];

            GCHandle handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            FpdfBitmapT? bitmap = null;
            try
            {
                bitmap = fpdfview.FPDFBitmapCreateEx(
                    finalWidth,
                    finalHeight,
                    FpdfBitmapBgra,
                    handle.AddrOfPinnedObject(),
                    stride);

                if (bitmap is null || bitmap.__Instance == IntPtr.Zero)
                {
                    return null;
                }

                // Pure white background
                fpdfview.FPDFBitmapFillRect(bitmap, 0, 0, finalWidth, finalHeight, 0xFFFFFFFFUL);
                fpdfview.FPDF_RenderPageBitmap(
                    bitmap,
                    page,
                    0,
                    0,
                    finalWidth,
                    finalHeight,
                    0,
                    FpdfAnnot | FpdfLcdText);
            }
            finally
            {
                if (bitmap is not null && bitmap.__Instance != IntPtr.Zero)
                {
                    fpdfview.FPDFBitmapDestroy(bitmap);
                }
                handle.Free();
            }

            if (darkMode)
            {
                ApplyDarkReadingTransform(pixels);
            }

            var buffer = new RenderedPageBuffer(pageIndex, finalWidth, finalHeight, pixels);
            PutCachedBufferLocked(cacheKey, buffer);
            return buffer;
        }
        finally
        {
            fpdfview.FPDF_ClosePage(page);
        }
    }

    /// <summary>
    /// Transforms a BGRA32 page buffer into an eye-friendly dark reading palette (#181B22 paper, #D8DEE9 text)
    /// using exact HSL lightness inversion (delta = 255 - max - min) so colored text, links, and charts
    /// preserve their original hue.
    /// </summary>
    public static void ApplyDarkReadingTransform(byte[] bgraPixels)
    {
        int len = bgraPixels.Length & ~3;
        for (int i = 0; i < len; i += 4)
        {
            int b = bgraPixels[i];
            int g = bgraPixels[i + 1];
            int r = bgraPixels[i + 2];

            int max = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
            int min = r <= g ? (r <= b ? r : b) : (g <= b ? g : b);
            int delta = 255 - max - min;

            int invB = b + delta;
            int invG = g + delta;
            int invR = r + delta;

            // Soften contrast into comfortable dark slate paper (#181B22 -> #D8DEE9)
            bgraPixels[i] = (byte)(34 + (invB * 199 + 127) / 255);
            bgraPixels[i + 1] = (byte)(27 + (invG * 195 + 127) / 255);
            bgraPixels[i + 2] = (byte)(24 + (invR * 192 + 127) / 255);
        }
    }

    /// <summary>
    /// Returns the PDFium character index at the given top-left page point (in points), or -1 if none.
    /// </summary>
    public async Task<int> GetCharIndexAtAsync(
        int pageIndex,
        PdfPointPt topLeftPt,
        double tolerancePt = 10.0,
        CancellationToken cancellationToken = default)
    {
        await _pdfLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (_document is null || pageIndex < 0 || pageIndex >= _pageDimensions.Count) return -1;
                var page = fpdfview.FPDF_LoadPage(_document, pageIndex);
                if (page is null || page.__Instance == IntPtr.Zero) return -1;
                try
                {
                    var textPage = fpdf_text.FPDFTextLoadPage(page);
                    if (textPage is null || textPage.__Instance == IntPtr.Zero) return -1;
                    try
                    {
                        var (pdfX, pdfY) = TopLeftPtToPdfiumPt(page, _pageDimensions[pageIndex], topLeftPt);
                        return FindNearestCharIndex(textPage, pdfX, pdfY, tolerancePt, allowFallbackNearest: true);
                    }
                    finally
                    {
                        fpdf_text.FPDFTextClosePage(textPage);
                    }
                }
                finally
                {
                    fpdfview.FPDF_ClosePage(page);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    /// <summary>
    /// Selects the full English word at <paramref name="topLeftPt"/> (preserving internal hyphens/apostrophes),
    /// computes exact highlight rectangles in top-left PDF points, and extracts surrounding paragraph context.
    /// </summary>
    public async Task<PdfSelectionResult?> SelectWordAtAsync(
        int pageIndex,
        PdfPointPt topLeftPt,
        CancellationToken cancellationToken = default)
    {
        await _pdfLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SelectWordAtLocked(pageIndex, topLeftPt), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    private PdfSelectionResult? SelectWordAtLocked(int pageIndex, PdfPointPt topLeftPt)
    {
        if (_document is null || pageIndex < 0 || pageIndex >= _pageDimensions.Count) return null;

        var dim = _pageDimensions[pageIndex];
        var page = fpdfview.FPDF_LoadPage(_document, pageIndex);
        if (page is null || page.__Instance == IntPtr.Zero) return null;

        try
        {
            var textPage = fpdf_text.FPDFTextLoadPage(page);
            if (textPage is null || textPage.__Instance == IntPtr.Zero) return null;

            try
            {
                int charCount = fpdf_text.FPDFTextCountChars(textPage);
                if (charCount <= 0) return null;

                var (pdfX, pdfY) = TopLeftPtToPdfiumPt(page, dim, topLeftPt);
                int hitIdx = fpdf_text.FPDFTextGetCharIndexAtPos(textPage, pdfX, pdfY, 10.0, 10.0);
                if (hitIdx < 0 || hitIdx >= charCount) return null;

                char hitChar = (char)fpdf_text.FPDFTextGetUnicode(textPage, hitIdx);
                if (!IsWordChar(hitChar))
                {
                    // Check immediate left/right neighbor in case user clicked edge punctuation
                    if (hitIdx > 0 && IsWordChar((char)fpdf_text.FPDFTextGetUnicode(textPage, hitIdx - 1)))
                    {
                        hitIdx--;
                    }
                    else if (hitIdx + 1 < charCount && IsWordChar((char)fpdf_text.FPDFTextGetUnicode(textPage, hitIdx + 1)))
                    {
                        hitIdx++;
                    }
                    else
                    {
                        return null;
                    }
                }

                int startIdx = hitIdx;
                while (startIdx > 0 && IsWordChar((char)fpdf_text.FPDFTextGetUnicode(textPage, startIdx - 1)))
                {
                    startIdx--;
                }

                int endIdx = hitIdx;
                while (endIdx + 1 < charCount && IsWordChar((char)fpdf_text.FPDFTextGetUnicode(textPage, endIdx + 1)))
                {
                    endIdx++;
                }

                // Trim leading/trailing hyphens or apostrophes so highlight box wraps cleanly
                while (startIdx < endIdx && IsEdgeTrimWordChar((char)fpdf_text.FPDFTextGetUnicode(textPage, startIdx)))
                {
                    startIdx++;
                }
                while (endIdx > startIdx && IsEdgeTrimWordChar((char)fpdf_text.FPDFTextGetUnicode(textPage, endIdx)))
                {
                    endIdx--;
                }

                int count = endIdx - startIdx + 1;
                string rawWord = ExtractTextRange(textPage, startIdx, count);
                string cleanedWord = GeminiPromptBuilder.CleanTappedWord(rawWord);
                if (string.IsNullOrWhiteSpace(cleanedWord)) return null;

                var bounds = ExtractHighlightRects(page, textPage, dim, startIdx, count);
                if (bounds.Count == 0) return null;

                string pageText = GetOrCachePageText(pageIndex, textPage, charCount);
                string context = GeminiPromptBuilder.ExtractSurroundingContext(
                    pageText: pageText,
                    startIndex: startIdx,
                    endIndex: endIdx + 1,
                    fallbackSelectedText: rawWord,
                    windowChars: 260);

                return new PdfSelectionResult(
                    PageIndex: pageIndex,
                    SelectedText: cleanedWord,
                    ContextText: context,
                    HighlightBoundsPt: bounds,
                    IsWord: true,
                    StartCharIndex: startIdx,
                    StopCharIndex: endIdx);
            }
            finally
            {
                fpdf_text.FPDFTextClosePage(textPage);
            }
        }
        finally
        {
            fpdfview.FPDF_ClosePage(page);
        }
    }

    /// <summary>
    /// Selects a contiguous character range [min(a,b)..max(a,b)] for streaming left-drag selection.
    /// </summary>
    public async Task<PdfSelectionResult?> SelectCharRangeAsync(
        int pageIndex,
        int startCharIndex,
        int endCharIndex,
        bool includeContext = true,
        CancellationToken cancellationToken = default)
    {
        await _pdfLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                () => SelectCharRangeLocked(pageIndex, startCharIndex, endCharIndex, includeContext),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    private PdfSelectionResult? SelectCharRangeLocked(
        int pageIndex,
        int startCharIndex,
        int endCharIndex,
        bool includeContext)
    {
        if (_document is null || pageIndex < 0 || pageIndex >= _pageDimensions.Count) return null;

        var dim = _pageDimensions[pageIndex];
        var page = fpdfview.FPDF_LoadPage(_document, pageIndex);
        if (page is null || page.__Instance == IntPtr.Zero) return null;

        try
        {
            var textPage = fpdf_text.FPDFTextLoadPage(page);
            if (textPage is null || textPage.__Instance == IntPtr.Zero) return null;

            try
            {
                int charCount = fpdf_text.FPDFTextCountChars(textPage);
                if (charCount <= 0) return null;

                int lo = Math.Clamp(Math.Min(startCharIndex, endCharIndex), 0, charCount - 1);
                int hi = Math.Clamp(Math.Max(startCharIndex, endCharIndex), lo, charCount - 1);
                int count = hi - lo + 1;

                string rawText = ExtractTextRange(textPage, lo, count);
                string cleanedText = GeminiPromptBuilder.CleanOcrText(rawText);
                if (string.IsNullOrWhiteSpace(cleanedText)) return null;

                var bounds = ExtractHighlightRects(page, textPage, dim, lo, count);
                if (bounds.Count == 0) return null;

                string context = string.Empty;
                if (includeContext)
                {
                    string pageText = GetOrCachePageText(pageIndex, textPage, charCount);
                    context = GeminiPromptBuilder.ExtractSurroundingContext(
                        pageText: pageText,
                        startIndex: lo,
                        endIndex: hi + 1,
                        fallbackSelectedText: rawText,
                        windowChars: 280);
                }

                return new PdfSelectionResult(
                    PageIndex: pageIndex,
                    SelectedText: cleanedText,
                    ContextText: context,
                    HighlightBoundsPt: bounds,
                    IsWord: false,
                    StartCharIndex: lo,
                    StopCharIndex: hi);
            }
            finally
            {
                fpdf_text.FPDFTextClosePage(textPage);
            }
        }
        finally
        {
            fpdfview.FPDF_ClosePage(page);
        }
    }

    /// <summary>
    /// Selects all text whose character boxes intersect/fall inside the user-drawn Alt rectangle
    /// <paramref name="boxTopLeftPt"/> (in top-left PDF points), ideal for multi-column PDFs.
    /// </summary>
    public async Task<PdfSelectionResult?> SelectRegionAsync(
        int pageIndex,
        PdfRectPt boxTopLeftPt,
        CancellationToken cancellationToken = default)
    {
        await _pdfLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SelectRegionLocked(pageIndex, boxTopLeftPt), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    private PdfSelectionResult? SelectRegionLocked(int pageIndex, PdfRectPt boxTopLeftPt)
    {
        if (_document is null || pageIndex < 0 || pageIndex >= _pageDimensions.Count) return null;

        var dim = _pageDimensions[pageIndex];
        double left = Math.Clamp(Math.Min(boxTopLeftPt.Left, boxTopLeftPt.Right), 0, dim.WidthPt);
        double right = Math.Clamp(Math.Max(boxTopLeftPt.Left, boxTopLeftPt.Right), 0, dim.WidthPt);
        double top = Math.Clamp(Math.Min(boxTopLeftPt.Top, boxTopLeftPt.Bottom), 0, dim.HeightPt);
        double bottom = Math.Clamp(Math.Max(boxTopLeftPt.Top, boxTopLeftPt.Bottom), 0, dim.HeightPt);

        if (right - left < 3 && bottom - top < 3)
        {
            return SelectWordAtLocked(pageIndex, new PdfPointPt((left + right) * 0.5, (top + bottom) * 0.5));
        }

        var page = fpdfview.FPDF_LoadPage(_document, pageIndex);
        if (page is null || page.__Instance == IntPtr.Zero) return null;

        try
        {
            var textPage = fpdf_text.FPDFTextLoadPage(page);
            if (textPage is null || textPage.__Instance == IntPtr.Zero) return null;

            try
            {
                int charCount = fpdf_text.FPDFTextCountChars(textPage);
                if (charCount <= 0) return null;

                // Convert the user rectangle into PDFium page coordinates
                var (pdfX1, pdfY1) = TopLeftPtToPdfiumPt(page, dim, new PdfPointPt(left, top));
                var (pdfX2, pdfY2) = TopLeftPtToPdfiumPt(page, dim, new PdfPointPt(right, bottom));
                double pdfLeft = Math.Min(pdfX1, pdfX2);
                double pdfRight = Math.Max(pdfX1, pdfX2);
                double pdfBottom = Math.Min(pdfY1, pdfY2);
                double pdfTop = Math.Max(pdfY1, pdfY2);

                // Extract bounded text directly via PDFium
                string boundedRaw = ExtractBoundedText(textPage, pdfLeft, pdfTop, pdfRight, pdfBottom);

                // Collect exact character runs inside the box so multi-column rectangles highlight ONLY
                // the boxed column without leaking across columns!
                var matchedIndices = new List<int>();
                for (int i = 0; i < charCount; i++)
                {
                    double cl = 0, cr = 0, cb = 0, ct = 0;
                    if (fpdf_text.FPDFTextGetCharBox(textPage, i, ref cl, ref cr, ref cb, ref ct) == 0)
                    {
                        continue;
                    }

                    double cx = (cl + cr) * 0.5;
                    double cy = (cb + ct) * 0.5;
                    if (cx >= pdfLeft && cx <= pdfRight && cy >= pdfBottom && cy <= pdfTop)
                    {
                        matchedIndices.Add(i);
                    }
                }

                string rawText = boundedRaw;
                var highlightRects = new List<PdfRectPt>();
                int firstCharIdx = -1;
                int lastCharIdx = -1;

                if (matchedIndices.Count > 0)
                {
                    firstCharIdx = matchedIndices[0];
                    lastCharIdx = matchedIndices[^1];

                    // Group contiguous char runs and call FPDFTextCountRects/GetRect per run
                    int runStart = matchedIndices[0];
                    int runPrev = matchedIndices[0];
                    var sbRuns = new StringBuilder();

                    for (int m = 1; m <= matchedIndices.Count; m++)
                    {
                        bool breaksRun = m == matchedIndices.Count || matchedIndices[m] > runPrev + 2;
                        if (breaksRun)
                        {
                            int runCount = runPrev - runStart + 1;
                            highlightRects.AddRange(ExtractHighlightRects(page, textPage, dim, runStart, runCount));
                            if (string.IsNullOrWhiteSpace(rawText))
                            {
                                if (sbRuns.Length > 0) sbRuns.Append(' ');
                                sbRuns.Append(ExtractTextRange(textPage, runStart, runCount));
                            }

                            if (m < matchedIndices.Count)
                            {
                                runStart = matchedIndices[m];
                                runPrev = matchedIndices[m];
                            }
                        }
                        else
                        {
                            runPrev = matchedIndices[m];
                        }
                    }

                    if (string.IsNullOrWhiteSpace(rawText))
                    {
                        rawText = sbRuns.ToString();
                    }
                }

                string cleanedText = GeminiPromptBuilder.CleanOcrText(rawText);
                if (string.IsNullOrWhiteSpace(cleanedText)) return null;

                if (highlightRects.Count == 0)
                {
                    highlightRects.Add(new PdfRectPt(left, top, right, bottom));
                }

                string pageText = GetOrCachePageText(pageIndex, textPage, charCount);
                string context = GeminiPromptBuilder.ExtractSurroundingContext(
                    pageText: pageText,
                    startIndex: firstCharIdx,
                    endIndex: lastCharIdx >= 0 ? lastCharIdx + 1 : -1,
                    fallbackSelectedText: rawText,
                    windowChars: 280);

                return new PdfSelectionResult(
                    PageIndex: pageIndex,
                    SelectedText: cleanedText,
                    ContextText: context,
                    HighlightBoundsPt: highlightRects,
                    IsWord: false,
                    StartCharIndex: firstCharIdx,
                    StopCharIndex: lastCharIdx);
            }
            finally
            {
                fpdf_text.FPDFTextClosePage(textPage);
            }
        }
        finally
        {
            fpdfview.FPDF_ClosePage(page);
        }
    }

    /// <summary>
    /// Adjusts an existing selection by keeping one boundary fixed (<paramref name="fixedCharIndex"/> or
    /// <paramref name="fixedTopLeftPt"/>) and moving the other boundary to <paramref name="movingTopLeftPt"/>.
    /// </summary>
    public async Task<PdfSelectionResult?> SelectBetweenBoundariesAsync(
        int pageIndex,
        int fixedCharIndex,
        PdfPointPt fixedTopLeftPt,
        PdfPointPt movingTopLeftPt,
        bool includeContext = true,
        CancellationToken cancellationToken = default)
    {
        await _pdfLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (_document is null || pageIndex < 0 || pageIndex >= _pageDimensions.Count) return null;

                var dim = _pageDimensions[pageIndex];
                var page = fpdfview.FPDF_LoadPage(_document, pageIndex);
                if (page is null || page.__Instance == IntPtr.Zero) return null;

                int resolvedFixed;
                int resolvedMoving;
                try
                {
                    var textPage = fpdf_text.FPDFTextLoadPage(page);
                    if (textPage is null || textPage.__Instance == IntPtr.Zero) return null;
                    try
                    {
                        var (movX, movY) = TopLeftPtToPdfiumPt(page, dim, movingTopLeftPt);
                        resolvedMoving = FindNearestCharIndex(textPage, movX, movY, 16.0, allowFallbackNearest: true);
                        if (resolvedMoving < 0) return null;

                        if (fixedCharIndex >= 0)
                        {
                            resolvedFixed = fixedCharIndex;
                        }
                        else
                        {
                            var (fixX, fixY) = TopLeftPtToPdfiumPt(page, dim, fixedTopLeftPt);
                            resolvedFixed = FindNearestCharIndex(textPage, fixX, fixY, 16.0, allowFallbackNearest: true);
                        }
                    }
                    finally
                    {
                        fpdf_text.FPDFTextClosePage(textPage);
                    }
                }
                finally
                {
                    fpdfview.FPDF_ClosePage(page);
                }

                if (resolvedFixed < 0 || resolvedMoving < 0) return null;
                return SelectCharRangeLocked(pageIndex, resolvedFixed, resolvedMoving, includeContext);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    private static (double PdfX, double PdfY) TopLeftPtToPdfiumPt(
        FpdfPageT page,
        PageDimension dim,
        PdfPointPt topLeftPt)
    {
        int sizeX = Math.Max(1, (int)Math.Round(dim.WidthPt * CoordPrecisionScale));
        int sizeY = Math.Max(1, (int)Math.Round(dim.HeightPt * CoordPrecisionScale));
        int devX = (int)Math.Round(Math.Clamp(topLeftPt.X, 0, dim.WidthPt) * CoordPrecisionScale);
        int devY = (int)Math.Round(Math.Clamp(topLeftPt.Y, 0, dim.HeightPt) * CoordPrecisionScale);

        double pdfX = 0;
        double pdfY = 0;
        if (fpdfview.FPDF_DeviceToPage(page, 0, 0, sizeX, sizeY, 0, devX, devY, ref pdfX, ref pdfY) != 0)
        {
            return (pdfX, pdfY);
        }

        // Standard bottom-left origin fallback
        return (topLeftPt.X, dim.HeightPt - topLeftPt.Y);
    }

    private static PdfRectPt PdfiumRectToTopLeftPt(
        FpdfPageT page,
        PageDimension dim,
        double pdfLeft,
        double pdfTop,
        double pdfRight,
        double pdfBottom)
    {
        int sizeX = Math.Max(1, (int)Math.Round(dim.WidthPt * CoordPrecisionScale));
        int sizeY = Math.Max(1, (int)Math.Round(dim.HeightPt * CoordPrecisionScale));

        int devX1 = 0, devY1 = 0, devX2 = 0, devY2 = 0;
        bool ok1 = fpdfview.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, pdfLeft, pdfTop, ref devX1, ref devY1) != 0;
        bool ok2 = fpdfview.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, pdfRight, pdfBottom, ref devX2, ref devY2) != 0;

        if (ok1 && ok2)
        {
            double x1 = devX1 / CoordPrecisionScale;
            double y1 = devY1 / CoordPrecisionScale;
            double x2 = devX2 / CoordPrecisionScale;
            double y2 = devY2 / CoordPrecisionScale;
            return new PdfRectPt(
                Left: Math.Clamp(Math.Min(x1, x2), 0, dim.WidthPt),
                Top: Math.Clamp(Math.Min(y1, y2), 0, dim.HeightPt),
                Right: Math.Clamp(Math.Max(x1, x2), 0, dim.WidthPt),
                Bottom: Math.Clamp(Math.Max(y1, y2), 0, dim.HeightPt));
        }

        return new PdfRectPt(
            Left: Math.Clamp(Math.Min(pdfLeft, pdfRight), 0, dim.WidthPt),
            Top: Math.Clamp(dim.HeightPt - Math.Max(pdfTop, pdfBottom), 0, dim.HeightPt),
            Right: Math.Clamp(Math.Max(pdfLeft, pdfRight), 0, dim.WidthPt),
            Bottom: Math.Clamp(dim.HeightPt - Math.Min(pdfTop, pdfBottom), 0, dim.HeightPt));
    }

    private static List<PdfRectPt> ExtractHighlightRects(
        FpdfPageT page,
        FpdfTextpageT textPage,
        PageDimension dim,
        int startIdx,
        int count)
    {
        var rects = new List<PdfRectPt>();
        int rectCount = fpdf_text.FPDFTextCountRects(textPage, startIdx, count);
        for (int i = 0; i < rectCount; i++)
        {
            double l = 0, t = 0, r = 0, b = 0;
            if (fpdf_text.FPDFTextGetRect(textPage, i, ref l, ref t, ref r, ref b) != 0)
            {
                var topLeftRect = PdfiumRectToTopLeftPt(page, dim, l, t, r, b);
                if (topLeftRect.Width > 0.5 && topLeftRect.Height > 0.5)
                {
                    rects.Add(topLeftRect);
                }
            }
        }
        return rects;
    }

    private static int FindNearestCharIndex(
        FpdfTextpageT textPage,
        double pdfX,
        double pdfY,
        double tolerancePt,
        bool allowFallbackNearest)
    {
        int idx = fpdf_text.FPDFTextGetCharIndexAtPos(textPage, pdfX, pdfY, tolerancePt, tolerancePt);
        if (idx >= 0) return idx;

        if (!allowFallbackNearest) return -1;

        // Larger tolerance probe
        idx = fpdf_text.FPDFTextGetCharIndexAtPos(textPage, pdfX, pdfY, tolerancePt * 3.0, tolerancePt * 2.5);
        if (idx >= 0) return idx;

        // Fallback: scan for closest character box center on the page (handles margins/gaps smoothly while dragging)
        int charCount = fpdf_text.FPDFTextCountChars(textPage);
        int bestIdx = -1;
        double bestDistSq = double.MaxValue;

        for (int i = 0; i < charCount; i++)
        {
            double cl = 0, cr = 0, cb = 0, ct = 0;
            if (fpdf_text.FPDFTextGetCharBox(textPage, i, ref cl, ref cr, ref cb, ref ct) == 0)
            {
                continue;
            }
            if (cr <= cl && ct <= cb) continue;

            double cx = (cl + cr) * 0.5;
            double cy = (cb + ct) * 0.5;
            double dx = cx - pdfX;
            double dy = (cy - pdfY) * 2.2; // Prefer same line strongly
            double dSq = dx * dx + dy * dy;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    private static string ExtractTextRange(FpdfTextpageT textPage, int startIdx, int count)
    {
        if (count <= 0) return string.Empty;
        ushort[] buffer = new ushort[count + 2];
        int written = fpdf_text.FPDFTextGetText(textPage, startIdx, count, ref buffer[0]);
        if (written <= 1) return string.Empty;
        int len = Math.Min(written - 1, buffer.Length);
        char[] chars = new char[len];
        for (int i = 0; i < len; i++)
        {
            chars[i] = (char)buffer[i];
        }
        return new string(chars);
    }

    private static string ExtractBoundedText(
        FpdfTextpageT textPage,
        double left,
        double top,
        double right,
        double bottom)
    {
        ushort dummy = 0;
        int needed = fpdf_text.FPDFTextGetBoundedText(textPage, left, top, right, bottom, ref dummy, 0);
        if (needed <= 0) return string.Empty;

        ushort[] buffer = new ushort[needed + 2];
        int written = fpdf_text.FPDFTextGetBoundedText(textPage, left, top, right, bottom, ref buffer[0], buffer.Length);
        if (written <= 0) return string.Empty;

        int len = written;
        while (len > 0 && buffer[len - 1] == 0) len--;
        char[] chars = new char[len];
        for (int i = 0; i < len; i++)
        {
            chars[i] = (char)buffer[i];
        }
        return new string(chars);
    }

    private string GetOrCachePageText(int pageIndex, FpdfTextpageT textPage, int charCount)
    {
        if (_pageTextCache.TryGetValue(pageIndex, out var cached))
        {
            return cached;
        }

        string text = ExtractTextRange(textPage, 0, charCount);
        _pageTextCache[pageIndex] = text;
        return text;
    }

    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || c == '-' || c == '\'' || c == '\u2019';

    private static bool IsEdgeTrimWordChar(char c) =>
        c == '-' || c == '\'' || c == '\u2019';

    private bool TryGetCachedBufferLocked(string key, out RenderedPageBuffer buffer)
    {
        if (_cacheMap.TryGetValue(key, out var node))
        {
            _cacheOrder.Remove(node);
            _cacheOrder.AddFirst(node);
            buffer = node.Value.Value;
            return true;
        }

        buffer = null!;
        return false;
    }

    private void PutCachedBufferLocked(string key, RenderedPageBuffer buffer)
    {
        if (_cacheMap.TryGetValue(key, out var existing))
        {
            _currentCacheBytes -= existing.Value.Value.ByteSize;
            _cacheOrder.Remove(existing);
            _cacheMap.Remove(key);
        }

        var node = new LinkedListNode<(string, RenderedPageBuffer)>((key, buffer));
        _cacheOrder.AddFirst(node);
        _cacheMap[key] = node;
        _currentCacheBytes += buffer.ByteSize;

        while (_currentCacheBytes > _maxCacheBytes && _cacheOrder.Last is not null && _cacheOrder.Count > 1)
        {
            var oldest = _cacheOrder.Last;
            _cacheOrder.RemoveLast();
            _cacheMap.Remove(oldest.Value.Key);
            _currentCacheBytes -= oldest.Value.Value.ByteSize;
        }
    }

    public async Task CloseAsync()
    {
        await _pdfLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CloseLocked();
        }
        finally
        {
            _pdfLock.Release();
        }
    }

    private void CloseLocked()
    {
        _cacheMap.Clear();
        _cacheOrder.Clear();
        _currentCacheBytes = 0;
        _pageTextCache.Clear();
        _pageDimensions.Clear();

        if (_document is not null && _document.__Instance != IntPtr.Zero)
        {
            fpdfview.FPDF_CloseDocument(_document);
            _document = null;
        }

        if (_mappedPointerAcquired && _mappedViewAccessor is not null)
        {
            _mappedViewAccessor.SafeMemoryMappedViewHandle.ReleasePointer();
            _mappedPointerAcquired = false;
        }

        _mappedViewAccessor?.Dispose();
        _mappedViewAccessor = null;

        _mappedFile?.Dispose();
        _mappedFile = null;

        _mappedFileStream?.Dispose();
        _mappedFileStream = null;

        _currentFilePath = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pdfLock.Wait();
        try
        {
            CloseLocked();
        }
        finally
        {
            _pdfLock.Release();
            _pdfLock.Dispose();
            ReleaseLibraryReference();
        }
    }
}

