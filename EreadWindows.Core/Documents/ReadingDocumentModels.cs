using EreadWindows.Core.Models;

namespace EreadWindows.Core.Documents;

public enum ReadingDocumentKind
{
    None = 0,
    Pdf = 1,
    Epub = 2,
    Text = 3,
    Markdown = 4,
    Clipboard = 5,
    Web = 6
}

public sealed record ReadingTocItem(
    string Title,
    int ChapterIndex,
    string? Anchor = null,
    int Depth = 0
);

public sealed record ReadingChapter(
    int Index,
    string Title,
    string SourceHref,
    string BodyHtml,
    string BaseAssetDir,
    IReadOnlyList<string>? StylesheetHrefs = null
);

public sealed class LoadedReflowableDocument : IDisposable
{
    private readonly Action? _disposeAction;

    public string DocumentId { get; }
    public ReadingDocumentKind Kind { get; }
    public string? FilePath { get; }
    public string Title { get; }
    public string? Author { get; }
    public IReadOnlyList<ReadingChapter> Chapters { get; }
    public IReadOnlyList<ReadingTocItem> TocItems { get; }
    public Func<string, ResourcePayload?>? AssetResolver { get; }

    public bool HasChapters => Chapters.Count > 1;
    public bool HasToc => TocItems.Count > 0;

    public LoadedReflowableDocument(
        string documentId,
        ReadingDocumentKind kind,
        string? filePath,
        string title,
        string? author,
        IReadOnlyList<ReadingChapter> chapters,
        IReadOnlyList<ReadingTocItem> tocItems,
        Func<string, ResourcePayload?>? assetResolver = null,
        Action? disposeAction = null)
    {
        DocumentId = documentId;
        Kind = kind;
        FilePath = filePath;
        Title = title;
        Author = author;
        Chapters = chapters;
        TocItems = tocItems;
        AssetResolver = assetResolver;
        _disposeAction = disposeAction;
    }

    public (int ChapterIndex, string? Anchor)? ResolveHref(string rawHref, string currentBaseDir)
    {
        if (string.IsNullOrWhiteSpace(rawHref))
        {
            return null;
        }

        string trimmed = rawHref.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string pathPart = trimmed;
        string? anchor = null;
        int hashIdx = trimmed.IndexOf('#');
        if (hashIdx >= 0)
        {
            pathPart = trimmed.Substring(0, hashIdx);
            anchor = hashIdx + 1 < trimmed.Length ? trimmed.Substring(hashIdx + 1) : null;
        }

        if (string.IsNullOrEmpty(pathPart))
        {
            return (-1, anchor); // Same-chapter anchor
        }

        string resolved = NormalizeZipPath(string.IsNullOrEmpty(currentBaseDir)
            ? pathPart
            : $"{currentBaseDir}/{pathPart}");

        for (int i = 0; i < Chapters.Count; i++)
        {
            if (string.Equals(Chapters[i].SourceHref, resolved, StringComparison.OrdinalIgnoreCase))
            {
                return (i, anchor);
            }
        }

        // Fallback: match by filename if relative path normalization differed slightly
        string targetFile = Path.GetFileName(resolved);
        if (!string.IsNullOrEmpty(targetFile))
        {
            for (int i = 0; i < Chapters.Count; i++)
            {
                if (string.Equals(Path.GetFileName(Chapters[i].SourceHref), targetFile, StringComparison.OrdinalIgnoreCase))
                {
                    return (i, anchor);
                }
            }
        }

        return null;
    }

    public static string NormalizeZipPath(string path)
    {
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(path);
        }
        catch
        {
            decoded = path;
        }

        var segments = decoded.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(segments.Length);
        foreach (string seg in segments)
        {
            if (seg == ".")
            {
                continue;
            }
            if (seg == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                continue;
            }
            stack.Add(seg);
        }

        return string.Join("/", stack);
    }

    public void Dispose()
    {
        _disposeAction?.Invoke();
    }
}

public static class SupportedReadingFormats
{
    public static readonly IReadOnlyList<string> AllExtensions =
    [
        ".pdf",
        ".epub",
        ".txt",
        ".md",
        ".markdown",
        ".html",
        ".htm"
    ];

    public static ReadingDocumentKind GetKind(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return ReadingDocumentKind.None;
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => ReadingDocumentKind.Pdf,
            ".epub" => ReadingDocumentKind.Epub,
            ".txt" => ReadingDocumentKind.Text,
            ".md" or ".markdown" => ReadingDocumentKind.Markdown,
            ".html" or ".htm" => ReadingDocumentKind.Web,
            _ => ReadingDocumentKind.None
        };
    }

    public static bool IsSupportedFile(string? filePath) => GetKind(filePath) != ReadingDocumentKind.None;

    public static bool IsPdf(string? filePath) => GetKind(filePath) == ReadingDocumentKind.Pdf;

    public static bool IsReflowableFile(string? filePath) => GetKind(filePath) is
        ReadingDocumentKind.Epub or ReadingDocumentKind.Text or ReadingDocumentKind.Markdown;
}

