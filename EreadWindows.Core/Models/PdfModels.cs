namespace EreadWindows.Core.Models;

public readonly record struct PdfPointPt(double X, double Y);

public readonly record struct PdfRectPt(double Left, double Top, double Right, double Bottom)
{
    public double Width => Math.Max(0, Right - Left);
    public double Height => Math.Max(0, Bottom - Top);
}

public sealed record PageDimension(int PageIndex, double WidthPt, double HeightPt)
{
    public double AspectRatio => HeightPt > 0 ? WidthPt / HeightPt : 0.707;
}

public sealed record PdfOpenResult(
    string FilePath,
    string Title,
    int PageCount,
    IReadOnlyList<PageDimension> PageDimensions
);

public sealed record PdfSelectionResult(
    int PageIndex,
    string SelectedText,
    string ContextText,
    IReadOnlyList<PdfRectPt> HighlightBoundsPt,
    bool IsWord,
    int StartCharIndex = -1,
    int StopCharIndex = -1
);

public sealed class RenderedPageBuffer
{
    public RenderedPageBuffer(int pageIndex, int widthPx, int heightPx, byte[] bgraBytes)
    {
        PageIndex = pageIndex;
        WidthPx = widthPx;
        HeightPx = heightPx;
        BgraBytes = bgraBytes;
    }

    public int PageIndex { get; }
    public int WidthPx { get; }
    public int HeightPx { get; }
    public byte[] BgraBytes { get; }
    public int ByteSize => BgraBytes.Length;
}

