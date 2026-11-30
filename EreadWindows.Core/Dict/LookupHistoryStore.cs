using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using EreadWindows.Core.Models;

namespace EreadWindows.Core.Dict;

/// <summary>
/// Thread-safe persistent store for word lookup history and frequency statistics.
/// - Aggregates globally by canonical dictionary headword (case-insensitive).
/// - Keeps only 4 persisted fields: word, count, pages (1-based PDF pages only), firstLookedUpAt.
/// - Applies in-memory 60-second anti-duplicate debouncing for repeat clicks at the same location.
/// </summary>
public sealed class LookupHistoryStore : IDisposable
{
    private readonly record struct RecentLookupEvent(
        DateTimeOffset Timestamp,
        LookupSource Source,
        int? PdfPageNumber);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string? _storagePath;
    private readonly TimeSpan _duplicateDebounceWindow;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private readonly object _ioLock = new();
    private readonly Dictionary<string, LookupHistoryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RecentLookupEvent> _recentEvents = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _saveDebounceCts;
    private bool _disposed;

    public event Action? Changed;

    public string? StoragePath => _storagePath;

    public LookupHistoryStore(
        string? storagePath = null,
        TimeSpan? duplicateDebounceWindow = null,
        Func<DateTimeOffset>? clock = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath) ? null : storagePath;
        _duplicateDebounceWindow = duplicateDebounceWindow ?? TimeSpan.FromSeconds(60);
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>
    /// Resolves the canonical headword from a dictionary lookup result.
    /// Returns null when the dictionary had 0 hits (unfound queries are not recorded).
    /// Prefers direct standalone headword hits; falls back to the first lemmatized headword when
    /// no dictionary matched directly.
    /// </summary>
    public static string? ResolveCanonicalWord(DictionaryLookupResult? result)
    {
        if (result is null || result.Hits.Count == 0)
        {
            return null;
        }

        DictionaryHit? chosen = null;
        foreach (var hit in result.Hits)
        {
            if (!hit.IsLemmaMatch && !string.IsNullOrWhiteSpace(hit.MatchedWord))
            {
                chosen = hit;
                break;
            }
        }

        chosen ??= result.Hits[0];

        string canonical = chosen.MatchedWord?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(canonical))
        {
            canonical = result.Query?.Trim() ?? string.Empty;
        }

        return string.IsNullOrWhiteSpace(canonical) ? null : canonical;
    }

    public void Load()
    {
        lock (_lock)
        {
            _entries.Clear();
            _recentEvents.Clear();

            if (string.IsNullOrWhiteSpace(_storagePath) || !File.Exists(_storagePath))
            {
                return;
            }

            try
            {
                string json = File.ReadAllText(_storagePath);
                var loaded = JsonSerializer.Deserialize<List<LookupHistoryEntry>>(json, JsonOptions);
                if (loaded is null)
                {
                    return;
                }

                foreach (var raw in loaded)
                {
                    if (raw is null || string.IsNullOrWhiteSpace(raw.Word))
                    {
                        continue;
                    }

                    string word = raw.Word.Trim();
                    int count = Math.Max(1, raw.Count);
                    DateTimeOffset firstAt = raw.FirstLookedUpAt == default
                        ? _clock()
                        : raw.FirstLookedUpAt;
                    var normalizedPages = NormalizePages(raw.Pages);

                    if (_entries.TryGetValue(word, out var existing))
                    {
                        existing.Count += count;
                        if (firstAt < existing.FirstLookedUpAt)
                        {
                            existing.FirstLookedUpAt = firstAt;
                        }
                        MergePages(existing.Pages, normalizedPages);
                    }
                    else
                    {
                        _entries[word] = new LookupHistoryEntry
                        {
                            Word = word,
                            Count = count,
                            Pages = normalizedPages,
                            FirstLookedUpAt = firstAt
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LookupHistoryStore] Failed to load history: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Records a successful lookup from a <see cref="DictionaryLookupResult"/>.
    /// Returns true if recorded, false if skipped (e.g. 0 hits or debounced repeat click).
    /// </summary>
    public bool RecordLookupResult(
        DictionaryLookupResult? result,
        LookupSource source,
        int? pdfPageNumber = null)
    {
        string? canonical = ResolveCanonicalWord(result);
        if (canonical is null)
        {
            return false;
        }

        return RecordLookup(canonical, source, pdfPageNumber);
    }

    /// <summary>
    /// Records a lookup for <paramref name="canonicalWord"/>.
    /// Only PDF lookups attach a 1-based page number. Repeat clicks of the same word at the
    /// same source and page within the debounce window (default 60s) are ignored.
    /// </summary>
    public bool RecordLookup(
        string canonicalWord,
        LookupSource source,
        int? pdfPageNumber = null)
    {
        string word = canonicalWord?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(word))
        {
            return false;
        }

        int? effectivePage = (source == LookupSource.Pdf && pdfPageNumber is > 0)
            ? pdfPageNumber.Value
            : null;
        DateTimeOffset now = _clock();

        lock (_lock)
        {
            if (_recentEvents.TryGetValue(word, out var recent))
            {
                TimeSpan elapsed = now - recent.Timestamp;
                if (elapsed >= TimeSpan.Zero &&
                    elapsed < _duplicateDebounceWindow &&
                    recent.Source == source &&
                    recent.PdfPageNumber == effectivePage)
                {
                    return false;
                }
            }

            _recentEvents[word] = new RecentLookupEvent(now, source, effectivePage);

            if (_entries.TryGetValue(word, out var existing))
            {
                existing.Count++;
                if (effectivePage.HasValue)
                {
                    InsertPageSortedUnique(existing.Pages, effectivePage.Value);
                }
            }
            else
            {
                var entry = new LookupHistoryEntry
                {
                    Word = word,
                    Count = 1,
                    FirstLookedUpAt = now,
                    Pages = effectivePage.HasValue ? new List<int> { effectivePage.Value } : new List<int>()
                };
                _entries[word] = entry;
            }
        }

        ScheduleDebouncedSave();
        Changed?.Invoke();
        return true;
    }

    public List<LookupHistoryEntry> Query(
        string? searchText = null,
        int minCount = 1,
        LookupHistorySortOrder sortOrder = LookupHistorySortOrder.FirstLookedUpDescending)
    {
        string filter = searchText?.Trim() ?? string.Empty;
        int threshold = Math.Max(1, minCount);
        bool hasNumericPageFilter = int.TryParse(filter, out int filterPage) && filterPage > 0;

        List<LookupHistoryEntry> snapshot;
        lock (_lock)
        {
            snapshot = new List<LookupHistoryEntry>(_entries.Count);
            foreach (var entry in _entries.Values)
            {
                if (entry.Count < threshold)
                {
                    continue;
                }

                if (filter.Length > 0)
                {
                    bool wordMatch = entry.Word.Contains(filter, StringComparison.OrdinalIgnoreCase);
                    bool pageMatch = hasNumericPageFilter && entry.Pages.Contains(filterPage);
                    if (!wordMatch && !pageMatch)
                    {
                        continue;
                    }
                }

                snapshot.Add(entry.Clone());
            }
        }

        return sortOrder switch
        {
            LookupHistorySortOrder.CountDescending => snapshot
                .OrderByDescending(e => e.Count)
                .ThenByDescending(e => e.FirstLookedUpAt)
                .ThenBy(e => e.Word, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            _ => snapshot
                .OrderByDescending(e => e.FirstLookedUpAt)
                .ThenByDescending(e => e.Count)
                .ThenBy(e => e.Word, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    public LookupHistorySummary GetSummary()
    {
        lock (_lock)
        {
            int total = 0;
            foreach (var entry in _entries.Values)
            {
                total += entry.Count;
            }
            return new LookupHistorySummary(_entries.Count, total);
        }
    }

    public bool RemoveWord(string word)
    {
        string key = word?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        bool removed;
        lock (_lock)
        {
            removed = _entries.Remove(key);
            _recentEvents.Remove(key);
        }

        if (removed)
        {
            ScheduleDebouncedSave();
            Changed?.Invoke();
        }

        return removed;
    }

    public void Clear()
    {
        bool hadAny;
        lock (_lock)
        {
            hadAny = _entries.Count > 0;
            _entries.Clear();
            _recentEvents.Clear();
        }

        if (hadAny)
        {
            FlushSave();
            Changed?.Invoke();
        }
    }

    public void ScheduleDebouncedSave()
    {
        if (string.IsNullOrWhiteSpace(_storagePath) || _disposed)
        {
            return;
        }

        CancellationToken token;
        lock (_lock)
        {
            if (_disposed) return;
            _saveDebounceCts?.Cancel();
            _saveDebounceCts?.Dispose();
            _saveDebounceCts = new CancellationTokenSource();
            token = _saveDebounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    FlushSave();
                }
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer save request
            }
        }, CancellationToken.None);
    }

    public void FlushSave()
    {
        if (string.IsNullOrWhiteSpace(_storagePath))
        {
            return;
        }

        List<LookupHistoryEntry> orderedSnapshot;
        lock (_lock)
        {
            _saveDebounceCts?.Cancel();
            _saveDebounceCts?.Dispose();
            _saveDebounceCts = null;

            orderedSnapshot = _entries.Values
                .OrderByDescending(e => e.FirstLookedUpAt)
                .ThenBy(e => e.Word, StringComparer.OrdinalIgnoreCase)
                .Select(e => e.Clone())
                .ToList();
        }

        lock (_ioLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_storagePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(orderedSnapshot, JsonOptions);
                string tmpPath = _storagePath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, _storagePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LookupHistoryStore] Failed to save history: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _saveDebounceCts?.Cancel();
            _saveDebounceCts?.Dispose();
            _saveDebounceCts = null;
        }
    }

    private static List<int> NormalizePages(IEnumerable<int>? rawPages)
    {
        var result = new List<int>();
        if (rawPages is null) return result;

        foreach (int p in rawPages)
        {
            if (p > 0)
            {
                InsertPageSortedUnique(result, p);
            }
        }
        return result;
    }

    private static void MergePages(List<int> target, IEnumerable<int> incoming)
    {
        foreach (int p in incoming)
        {
            if (p > 0)
            {
                InsertPageSortedUnique(target, p);
            }
        }
    }

    private static void InsertPageSortedUnique(List<int> sortedPages, int pageNumber)
    {
        int idx = sortedPages.BinarySearch(pageNumber);
        if (idx < 0)
        {
            sortedPages.Insert(~idx, pageNumber);
        }
    }
}
