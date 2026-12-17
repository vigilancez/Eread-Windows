using EreadWindows.Core.Models;

namespace EreadWindows.Core.Documents;

/// <summary>
/// Persisted snapshot of an open reading tab in <see cref="AppSettings"/>.
/// </summary>
public sealed class PersistedReaderTab
{
    public string TabId { get; set; } = string.Empty;
    public ReadingDocumentKind Kind { get; set; } = ReadingDocumentKind.None;
    public string Title { get; set; } = string.Empty;
    public string? FilePath { get; set; }
    public string? Url { get; set; }
    public string? ClipboardStorageKey { get; set; }
    public int PositionIndex { get; set; }
    public double ScrollRatio { get; set; }

    public PersistedReaderTab Clone() => new()
    {
        TabId = TabId,
        Kind = Kind,
        Title = Title,
        FilePath = FilePath,
        Url = Url,
        ClipboardStorageKey = ClipboardStorageKey,
        PositionIndex = PositionIndex,
        ScrollRatio = ScrollRatio
    };
}

/// <summary>
/// In-memory runtime state for an open reading tab (PDF, EPUB, TXT, Markdown, Clipboard, or Web).
/// </summary>
public sealed class ReaderDocumentTab
{
    public string TabId { get; init; } = string.Empty;
    public ReadingDocumentKind Kind { get; init; }
    public string Title { get; set; } = string.Empty;
    public string? FilePath { get; init; }
    public string? Url { get; set; }
    public string? ClipboardText { get; set; }
    public string? ClipboardStorageKey { get; set; }

    /// <summary>0-based PDF page index or reflowable chapter index.</summary>
    public int PositionIndex { get; set; }

    /// <summary>0..1 scroll fraction within the active PDF page or reflowable chapter.</summary>
    public double ScrollRatio { get; set; }

    public bool IsPdf => Kind == ReadingDocumentKind.Pdf;
    public bool IsClipboard => Kind == ReadingDocumentKind.Clipboard;
    public bool IsWeb => Kind == ReadingDocumentKind.Web;

    public PersistedReaderTab ToPersisted() => new()
    {
        TabId = TabId,
        Kind = Kind,
        Title = Title,
        FilePath = FilePath,
        Url = Url,
        ClipboardStorageKey = ClipboardStorageKey,
        PositionIndex = Math.Max(0, PositionIndex),
        ScrollRatio = Math.Clamp(ScrollRatio, 0.0, 1.0)
    };
}

/// <summary>
/// Manages the ordered list of open reading tabs, deduplication, switching, closing, and snapshot serialization.
/// </summary>
public sealed class ReaderTabManager
{
    private readonly List<ReaderDocumentTab> _tabs = new();
    private string? _activeTabId;

    public IReadOnlyList<ReaderDocumentTab> Tabs => _tabs;
    public int Count => _tabs.Count;
    public bool ShouldShowTabBar => _tabs.Count >= 2;
    public string? ActiveTabId => _activeTabId;

    public ReaderDocumentTab? ActiveTab =>
        string.IsNullOrEmpty(_activeTabId)
            ? null
            : _tabs.FirstOrDefault(t => string.Equals(t.TabId, _activeTabId, StringComparison.Ordinal));

    public int ActiveIndex =>
        string.IsNullOrEmpty(_activeTabId)
            ? -1
            : _tabs.FindIndex(t => string.Equals(t.TabId, _activeTabId, StringComparison.Ordinal));

    public ReaderDocumentTab? FindById(string? tabId) =>
        string.IsNullOrWhiteSpace(tabId)
            ? null
            : _tabs.FirstOrDefault(t => string.Equals(t.TabId, tabId, StringComparison.Ordinal));

    public ReaderDocumentTab? FindByFilePath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        string normalized = NormalizePath(filePath);
        return _tabs.FirstOrDefault(t =>
            !string.IsNullOrWhiteSpace(t.FilePath) &&
            string.Equals(NormalizePath(t.FilePath), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public ReaderDocumentTab? FindByClipboardText(string? rawText)
    {
        string normalized = NormalizeClipboardText(rawText);
        if (string.IsNullOrEmpty(normalized)) return null;
        return _tabs.FirstOrDefault(t =>
            t.IsClipboard &&
            string.Equals(NormalizeClipboardText(t.ClipboardText), normalized, StringComparison.Ordinal));
    }

    /// <summary>
    /// Opens or activates a local file tab. If a tab with the same file path is already open,
    /// activates it without creating a duplicate.
    /// </summary>
    public (ReaderDocumentTab Tab, bool CreatedNew) OpenOrActivateFile(
        string filePath,
        ReadingDocumentKind kind,
        string? title = null,
        int initialPositionIndex = 0,
        double initialScrollRatio = 0.0)
    {
        var existing = FindByFilePath(filePath);
        if (existing is not null)
        {
            _activeTabId = existing.TabId;
            return (existing, false);
        }

        string safeTitle = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(safeTitle))
        {
            safeTitle = Path.GetFileName(filePath);
        }

        var tab = new ReaderDocumentTab
        {
            TabId = CreateTabId(),
            Kind = kind,
            Title = safeTitle,
            FilePath = filePath,
            PositionIndex = Math.Max(0, initialPositionIndex),
            ScrollRatio = Math.Clamp(initialScrollRatio, 0.0, 1.0)
        };

        _tabs.Add(tab);
        _activeTabId = tab.TabId;
        return (tab, true);
    }

    /// <summary>
    /// Opens a new independent clipboard tab named from its content summary, or activates an
    /// existing clipboard tab if its normalized text is identical.
    /// </summary>
    public (ReaderDocumentTab Tab, bool CreatedNew) OpenOrActivateClipboard(
        string rawText,
        string? title = null,
        string? storageKey = null)
    {
        string trimmed = NormalizeClipboardText(rawText);
        var existing = FindByClipboardText(trimmed);
        if (existing is not null)
        {
            _activeTabId = existing.TabId;
            return (existing, false);
        }

        string resolvedTitle = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : DeriveClipboardTabTitle(trimmed);

        var tab = new ReaderDocumentTab
        {
            TabId = CreateTabId(),
            Kind = ReadingDocumentKind.Clipboard,
            Title = resolvedTitle,
            ClipboardText = trimmed,
            ClipboardStorageKey = storageKey,
            PositionIndex = 0,
            ScrollRatio = 0.0
        };

        _tabs.Add(tab);
        _activeTabId = tab.TabId;
        return (tab, true);
    }

    public ReaderDocumentTab? FindByWebUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (LocalWebMappingHelper.TryExtractLocalFilePath(url, out string targetLocal))
        {
            string normalizedTarget = NormalizePath(targetLocal);
            return _tabs.FirstOrDefault(t =>
                t.IsWeb &&
                LocalWebMappingHelper.TryExtractLocalFilePath(t.Url, out string existingLocal) &&
                string.Equals(NormalizePath(existingLocal), normalizedTarget, StringComparison.OrdinalIgnoreCase));
        }

        string trimmed = url.Trim();
        return _tabs.FirstOrDefault(t =>
            t.IsWeb &&
            !string.IsNullOrWhiteSpace(t.Url) &&
            string.Equals(t.Url.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Opens or activates a web reading tab matching the URL or local HTML file path.
    /// </summary>
    public (ReaderDocumentTab Tab, bool CreatedNew) OpenOrActivateWebUrl(string url, string? title = null)
    {
        var existing = FindByWebUrl(url);
        if (existing is not null)
        {
            _activeTabId = existing.TabId;
            return (existing, false);
        }

        var tab = OpenWebTab(url, title);
        return (tab, true);
    }

    /// <summary>
    /// Opens a new independent web reading tab (either at a target URL or the built-in start page).
    /// </summary>
    public ReaderDocumentTab OpenWebTab(string? url = null, string? title = null)
    {
        string? cleanedUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        string resolvedTitle = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : (!string.IsNullOrWhiteSpace(cleanedUrl)
                ? WebNavigationHelper.DeriveShortTitleFromUrl(cleanedUrl)
                : "英文精读起始页");

        var tab = new ReaderDocumentTab
        {
            TabId = CreateTabId(),
            Kind = ReadingDocumentKind.Web,
            Title = resolvedTitle,
            Url = cleanedUrl,
            PositionIndex = 0,
            ScrollRatio = 0.0
        };

        _tabs.Add(tab);
        _activeTabId = tab.TabId;
        return tab;
    }

    public void UpdateTabWebLocation(string tabId, string? url, string? title)
    {
        var tab = FindById(tabId);
        if (tab is null || !tab.IsWeb) return;

        tab.Url = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        if (!string.IsNullOrWhiteSpace(title))
        {
            tab.Title = title.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(tab.Url))
        {
            tab.Title = WebNavigationHelper.DeriveShortTitleFromUrl(tab.Url);
        }
        else
        {
            tab.Title = "英文精读起始页";
        }
    }

    public bool Activate(string tabId)
    {
        var target = FindById(tabId);
        if (target is null) return false;
        _activeTabId = target.TabId;
        return true;
    }

    public ReaderDocumentTab? CycleActive(int step)
    {
        if (_tabs.Count < 2) return ActiveTab;

        int current = ActiveIndex;
        if (current < 0) current = 0;

        int next = ((current + step) % _tabs.Count + _tabs.Count) % _tabs.Count;
        _activeTabId = _tabs[next].TabId;
        return _tabs[next];
    }

    /// <summary>
    /// Removes a tab and returns the removed tab along with the newly active tab (if any).
    /// </summary>
    public (ReaderDocumentTab? Removed, ReaderDocumentTab? NextActive, bool ActiveChanged) CloseTab(string tabId)
    {
        int idx = _tabs.FindIndex(t => string.Equals(t.TabId, tabId, StringComparison.Ordinal));
        if (idx < 0)
        {
            return (null, ActiveTab, false);
        }

        var removed = _tabs[idx];
        bool wasActive = string.Equals(_activeTabId, removed.TabId, StringComparison.Ordinal);
        _tabs.RemoveAt(idx);

        if (!wasActive)
        {
            return (removed, ActiveTab, false);
        }

        if (_tabs.Count == 0)
        {
            _activeTabId = null;
            return (removed, null, true);
        }

        int nextIdx = Math.Min(idx, _tabs.Count - 1);
        _activeTabId = _tabs[nextIdx].TabId;
        return (removed, _tabs[nextIdx], true);
    }

    public void UpdateActivePosition(int positionIndex, double scrollRatio)
    {
        var active = ActiveTab;
        if (active is null) return;
        active.PositionIndex = Math.Max(0, positionIndex);
        active.ScrollRatio = Math.Clamp(scrollRatio, 0.0, 1.0);
    }

    public void UpdateTabTitle(string tabId, string title)
    {
        var tab = FindById(tabId);
        if (tab is null || string.IsNullOrWhiteSpace(title)) return;
        tab.Title = title.Trim();
    }

    public void Clear()
    {
        _tabs.Clear();
        _activeTabId = null;
    }

    public List<PersistedReaderTab> ExportPersistedTabs() =>
        _tabs.Select(t => t.ToPersisted()).ToList();

    /// <summary>
    /// Restores tabs from persisted settings using callbacks for file existence and clipboard text loading.
    /// </summary>
    public ReaderDocumentTab? RestoreFromPersisted(
        IEnumerable<PersistedReaderTab>? persistedTabs,
        string? activeTabId,
        Func<string, bool> fileExists,
        Func<string, string?> loadClipboardText)
    {
        _tabs.Clear();
        _activeTabId = null;

        if (persistedTabs is null)
        {
            return null;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in persistedTabs)
        {
            if (item is null) continue;

            string tabId = !string.IsNullOrWhiteSpace(item.TabId) && seenIds.Add(item.TabId)
                ? item.TabId
                : CreateTabId();
            seenIds.Add(tabId);

            if (item.Kind == ReadingDocumentKind.Clipboard)
            {
                if (string.IsNullOrWhiteSpace(item.ClipboardStorageKey)) continue;
                string? text = loadClipboardText(item.ClipboardStorageKey);
                if (string.IsNullOrWhiteSpace(text)) continue;

                string trimmed = NormalizeClipboardText(text);
                string title = !string.IsNullOrWhiteSpace(item.Title)
                    ? item.Title.Trim()
                    : DeriveClipboardTabTitle(trimmed);

                _tabs.Add(new ReaderDocumentTab
                {
                    TabId = tabId,
                    Kind = ReadingDocumentKind.Clipboard,
                    Title = title,
                    ClipboardText = trimmed,
                    ClipboardStorageKey = item.ClipboardStorageKey,
                    PositionIndex = Math.Max(0, item.PositionIndex),
                    ScrollRatio = Math.Clamp(item.ScrollRatio, 0.0, 1.0)
                });
                continue;
            }

            if (item.Kind == ReadingDocumentKind.Web)
            {
                string? savedUrl = string.IsNullOrWhiteSpace(item.Url) ? null : item.Url.Trim();
                if (!string.IsNullOrWhiteSpace(savedUrl) &&
                    LocalWebMappingHelper.TryExtractLocalFilePath(savedUrl, out string localHtmlPath) &&
                    !fileExists(localHtmlPath))
                {
                    continue;
                }

                string webTitle = !string.IsNullOrWhiteSpace(item.Title)
                    ? item.Title.Trim()
                    : (!string.IsNullOrWhiteSpace(savedUrl)
                        ? WebNavigationHelper.DeriveShortTitleFromUrl(savedUrl)
                        : "英文精读起始页");

                _tabs.Add(new ReaderDocumentTab
                {
                    TabId = tabId,
                    Kind = ReadingDocumentKind.Web,
                    Title = webTitle,
                    Url = savedUrl,
                    PositionIndex = 0,
                    ScrollRatio = 0.0
                });
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.FilePath)) continue;
            if (!SupportedReadingFormats.IsSupportedFile(item.FilePath)) continue;
            if (!fileExists(item.FilePath)) continue;

            string normPath = NormalizePath(item.FilePath);
            if (!seenPaths.Add(normPath)) continue;

            var kind = SupportedReadingFormats.GetKind(item.FilePath);
            string fileTitle = !string.IsNullOrWhiteSpace(item.Title)
                ? item.Title.Trim()
                : Path.GetFileNameWithoutExtension(item.FilePath);

            _tabs.Add(new ReaderDocumentTab
            {
                TabId = tabId,
                Kind = kind,
                Title = string.IsNullOrWhiteSpace(fileTitle) ? Path.GetFileName(item.FilePath) : fileTitle,
                FilePath = item.FilePath,
                PositionIndex = Math.Max(0, item.PositionIndex),
                ScrollRatio = Math.Clamp(item.ScrollRatio, 0.0, 1.0)
            });
        }

        if (_tabs.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(activeTabId) &&
            _tabs.Any(t => string.Equals(t.TabId, activeTabId, StringComparison.Ordinal)))
        {
            _activeTabId = activeTabId;
        }
        else
        {
            _activeTabId = _tabs[0].TabId;
        }

        return ActiveTab;
    }

    public static string DeriveClipboardTabTitle(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return "剪贴板精读";
        }

        string firstLine = rawText
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0) ?? string.Empty;

        if (firstLine.Length == 0)
        {
            return "剪贴板精读";
        }

        const int maxLen = 28;
        if (firstLine.Length > maxLen)
        {
            firstLine = firstLine[..maxLen].TrimEnd() + "…";
        }

        return firstLine;
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return path.Trim();
        }
    }

    private static string NormalizeClipboardText(string? rawText) =>
        (rawText ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Trim();

    private static string CreateTabId() => Guid.NewGuid().ToString("N")[..12];
}
