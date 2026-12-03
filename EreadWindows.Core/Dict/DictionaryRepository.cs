using System.Net;
using System.Security.Cryptography;
using System.Text;
using EreadWindows.Core.Models;

namespace EreadWindows.Core.Dict;

/// <summary>
/// Manages offline MDict (.mdx + .mdd + external .css/.js/.ini) dictionaries on Windows:
/// - Zero-copy recursive scanning across one or more user-selected local folders.
/// - Pairs companion .mdd files (&lt;base&gt;.mdd, &lt;base&gt;.1.mdd, ...) and external .css files.
/// - Multi-dictionary GoldenDict-style lookup with English lemmatization fallback and fuzzy suggestions.
/// - Per-dictionary URL rewriting targeting the embedded Kestrel loopback server and automatic
///   Ogg Speex (.spx) to audio/wav transcoding.
/// </summary>
public sealed class DictionaryRepository : IDisposable
{
    private sealed class LoadedDict
    {
        public required string Id { get; init; }
        public required string MdxPath { get; init; }
        public required string RelativePath { get; init; }
        public required string FolderPath { get; init; }
        public required MdictReader Reader { get; init; }
        public required List<MdictReader> MddReaders { get; init; }
        public required List<string> CssFileNames { get; init; }
        public required long FileSizeBytes { get; init; }
    }

    private readonly record struct LookupCacheKey(string Query, bool DarkMode, string BaseUrl);

    private const int LookupCacheCapacity = 8;

    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly Dictionary<string, LoadedDict> _loadedDicts = new(StringComparer.OrdinalIgnoreCase);
    private volatile IReadOnlyDictionary<string, LoadedDict> _snapshot =
        new Dictionary<string, LoadedDict>(StringComparer.OrdinalIgnoreCase);
    private volatile IReadOnlyList<LoadedDict> _orderedSnapshot = Array.Empty<LoadedDict>();

    private readonly HashSet<string> _disabledIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _orderedIds = new();
    private readonly List<string> _scanFolders = new();

    private readonly object _lookupCacheLock = new();
    private readonly Dictionary<LookupCacheKey, LinkedListNode<(LookupCacheKey Key, DictionaryLookupResult Value)>> _lookupCacheMap = new();
    private readonly LinkedList<(LookupCacheKey Key, DictionaryLookupResult Value)> _lookupCacheOrder = new();

    /// <summary>
    /// Base URL prefix used when generating HTML resource links (e.g. "http://127.0.0.1:54321").
    /// Defaults to HtmlResourceRewriter.DefaultVirtualHost for offline/unit-test usage.
    /// </summary>
    public string BaseUrl { get; set; } = HtmlResourceRewriter.DefaultVirtualHost;

    public IReadOnlyList<string> GetScanFolders()
    {
        lock (_scanFolders)
        {
            return _scanFolders.ToList();
        }
    }

    public IReadOnlySet<string> GetDisabledIds()
    {
        lock (_disabledIds)
        {
            return new HashSet<string>(_disabledIds, StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task<List<LoadedDictionaryInfo>> ConfigureAndScanAsync(
        IEnumerable<string> folders,
        IEnumerable<string>? disabledIds = null,
        IEnumerable<string>? orderedIds = null,
        CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_scanFolders)
            {
                _scanFolders.Clear();
                foreach (var folder in folders)
                {
                    if (!string.IsNullOrWhiteSpace(folder))
                    {
                        string normalized = Path.GetFullPath(folder.Trim());
                        if (!_scanFolders.Any(f => f.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                        {
                            _scanFolders.Add(normalized);
                        }
                    }
                }
            }

            if (disabledIds is not null)
            {
                lock (_disabledIds)
                {
                    _disabledIds.Clear();
                    foreach (var id in disabledIds)
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            _disabledIds.Add(id);
                        }
                    }
                }
            }

            if (orderedIds is not null)
            {
                UpdateOrderedIdsLocked(orderedIds);
            }

            return await Task.Run(() => ReloadFromDiskInternal(cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<List<LoadedDictionaryInfo>> SetDictionaryOrderAsync(
        IEnumerable<string> orderedIds,
        CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            UpdateOrderedIdsLocked(orderedIds);
            RebuildOrderedSnapshotLocked();
            InvalidateLookupCache();
            return BuildInfoListLocked();
        }
        finally
        {
            _mutex.Release();
        }
    }

    public IReadOnlyList<string> GetDictionaryOrder()
    {
        lock (_orderedIds)
        {
            return _orderedIds.ToList();
        }
    }

    private void UpdateOrderedIdsLocked(IEnumerable<string> orderedIds)
    {
        lock (_orderedIds)
        {
            _orderedIds.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in orderedIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                {
                    string trimmed = id.Trim();
                    if (seen.Add(trimmed))
                    {
                        _orderedIds.Add(trimmed);
                    }
                }
            }
        }
    }

    public async Task<List<LoadedDictionaryInfo>> RescanAsync(CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ReloadFromDiskInternal(cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<List<LoadedDictionaryInfo>> SetDictionaryEnabledAsync(
        string dictId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_disabledIds)
            {
                if (enabled)
                {
                    _disabledIds.Remove(dictId);
                }
                else
                {
                    _disabledIds.Add(dictId);
                }
            }
            InvalidateLookupCache();
            return BuildInfoListLocked();
        }
        finally
        {
            _mutex.Release();
        }
    }

    public List<LoadedDictionaryInfo> GetLoadedDictionaries()
    {
        var ordered = _orderedSnapshot;
        HashSet<string> disabled;
        lock (_disabledIds)
        {
            disabled = new HashSet<string>(_disabledIds, StringComparer.OrdinalIgnoreCase);
        }

        return ordered.Select(d => new LoadedDictionaryInfo(
            Id: d.Id,
            Title: d.Reader.Title,
            FileName: Path.GetFileName(d.MdxPath),
            RelativePath: d.RelativePath,
            FullPath: d.MdxPath,
            EntryCount: d.Reader.EntryCount,
            FileSizeBytes: d.FileSizeBytes,
            HasMdd: d.MddReaders.Count > 0,
            HasExternalCss: d.CssFileNames.Count > 0,
            Enabled: !disabled.Contains(d.Id))).ToList();
    }

    /// <summary>
    /// Queries all enabled MDX dictionaries for <paramref name="word"/>. Falls back to English
    /// lemmatization when an exact entry is not present, and collects nearby suggestions when
    /// nothing matches.
    /// </summary>
    public Task<DictionaryLookupResult> LookupAsync(
        string word,
        CancellationToken cancellationToken = default)
        => LookupAsync(word, darkMode: false, cancellationToken);

    public async Task<DictionaryLookupResult> LookupAsync(
        string word,
        bool darkMode,
        CancellationToken cancellationToken = default)
    {
        string cleanQuery = word?.Trim() ?? string.Empty;
        if (cleanQuery.Length == 0)
        {
            return new DictionaryLookupResult(string.Empty, Array.Empty<DictionaryHit>(), Array.Empty<string>(), string.Empty);
        }

        var cacheKey = new LookupCacheKey(cleanQuery, darkMode, BaseUrl);
        if (TryGetCachedLookup(cacheKey, out var cached))
        {
            return cached;
        }

        var result = await Task.Run(() => LookupCore(cleanQuery, darkMode), cancellationToken).ConfigureAwait(false);
        if (result.Hits.Count > 0)
        {
            PutCachedLookup(cacheKey, result);
        }
        return result;
    }

    public void InvalidateLookupCache()
    {
        lock (_lookupCacheLock)
        {
            _lookupCacheMap.Clear();
            _lookupCacheOrder.Clear();
        }
    }

    private bool TryGetCachedLookup(LookupCacheKey key, out DictionaryLookupResult result)
    {
        lock (_lookupCacheLock)
        {
            if (_lookupCacheMap.TryGetValue(key, out var node))
            {
                _lookupCacheOrder.Remove(node);
                _lookupCacheOrder.AddFirst(node);
                result = node.Value.Value;
                return true;
            }
        }

        result = null!;
        return false;
    }

    private void PutCachedLookup(LookupCacheKey key, DictionaryLookupResult result)
    {
        lock (_lookupCacheLock)
        {
            if (_lookupCacheMap.TryGetValue(key, out var existing))
            {
                _lookupCacheOrder.Remove(existing);
                existing.Value = (key, result);
                _lookupCacheOrder.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<(LookupCacheKey, DictionaryLookupResult)>((key, result));
            _lookupCacheOrder.AddFirst(node);
            _lookupCacheMap[key] = node;

            while (_lookupCacheMap.Count > LookupCacheCapacity && _lookupCacheOrder.Last is not null)
            {
                var oldest = _lookupCacheOrder.Last;
                _lookupCacheOrder.RemoveLast();
                _lookupCacheMap.Remove(oldest.Value.Key);
            }
        }
    }

    private DictionaryLookupResult LookupCore(string cleanQuery, bool darkMode)
    {
        var snap = _snapshot;
        var ordered = _orderedSnapshot;
        HashSet<string> disabled;
        lock (_disabledIds)
        {
            disabled = new HashSet<string>(_disabledIds, StringComparer.OrdinalIgnoreCase);
        }

        var activeDicts = ordered.Where(d => !disabled.Contains(d.Id)).ToList();
        if (activeDicts.Count == 0)
        {
            return new DictionaryLookupResult(cleanQuery, Array.Empty<DictionaryHit>(), Array.Empty<string>(), string.Empty);
        }

        var hits = new List<DictionaryHit>();
        List<string>? lemmaCandidates = null;

        foreach (var dict in activeDicts)
        {
            List<MdictEntryMatch> direct;
            try
            {
                direct = dict.Reader.LookupWord(cleanQuery);
            }
            catch
            {
                direct = new List<MdictEntryMatch>();
            }

            if (direct.Count > 0)
            {
                hits.Add(new DictionaryHit(
                    DictId: dict.Id,
                    DictTitle: dict.Reader.Title,
                    MatchedWord: direct[0].Headword,
                    IsLemmaMatch: false,
                    Entries: direct));
                continue;
            }

            lemmaCandidates ??= EnglishLemmatizer.GenerateCandidates(cleanQuery);
            foreach (var candidate in lemmaCandidates)
            {
                List<MdictEntryMatch> lemmaEntries;
                try
                {
                    lemmaEntries = dict.Reader.LookupWord(candidate);
                }
                catch
                {
                    lemmaEntries = new List<MdictEntryMatch>();
                }

                if (lemmaEntries.Count > 0)
                {
                    hits.Add(new DictionaryHit(
                        DictId: dict.Id,
                        DictTitle: dict.Reader.Title,
                        MatchedWord: lemmaEntries[0].Headword,
                        IsLemmaMatch: true,
                        Entries: lemmaEntries));
                    break;
                }
            }
        }

        var suggestions = new List<string>();
        if (hits.Count == 0)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dict in activeDicts)
            {
                List<string> s;
                try
                {
                    s = dict.Reader.SuggestWords(cleanQuery, limit: 6);
                }
                catch
                {
                    s = new List<string>();
                }

                foreach (var item in s)
                {
                    if (seen.Add(item))
                    {
                        suggestions.Add(item);
                        if (suggestions.Count >= 12) break;
                    }
                }
                if (suggestions.Count >= 12) break;
            }
        }

        string html = hits.Count > 0 ? BuildGoldenDictHtml(cleanQuery, hits, snap, darkMode) : string.Empty;
        return new DictionaryLookupResult(cleanQuery, hits, suggestions, html);
    }

    /// <summary>
    /// Resolves a dictionary asset (/d/{dictId}/{path}) from external sibling files first, then
    /// companion .mdd archives. Automatically transcodes Ogg Speex (.spx) audio to audio/wav.
    /// </summary>
    public ResourcePayload? ResolveResource(string dictId, string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string decodedPath;
        try
        {
            decodedPath = Uri.UnescapeDataString(rawPath);
        }
        catch
        {
            decodedPath = rawPath;
        }

        string cleanRelative = decodedPath.TrimStart('/', '\\').Split('?', '#')[0];
        if (cleanRelative.Length == 0)
        {
            return null;
        }

        var snap = _snapshot;
        if (!string.IsNullOrEmpty(dictId))
        {
            return snap.TryGetValue(dictId, out var dict)
                ? ResolveResourceFromDict(dict, cleanRelative)
                : null;
        }

        HashSet<string> disabled;
        lock (_disabledIds)
        {
            disabled = new HashSet<string>(_disabledIds, StringComparer.OrdinalIgnoreCase);
        }

        foreach (var dict in _orderedSnapshot.OrderBy(d => disabled.Contains(d.Id) ? 1 : 0))
        {
            var resolved = ResolveResourceFromDict(dict, cleanRelative);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static ResourcePayload? ResolveResourceFromDict(LoadedDict dict, string cleanRelative)
    {
        // 1. External sibling file in the dictionary's folder
        string? externalPath = FindExternalFile(dict.FolderPath, cleanRelative);
        if (externalPath is not null)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(externalPath);
                return WrapWithSpeexTranscodeIfNeeded(cleanRelative, bytes);
            }
            catch
            {
                // Fall through to .mdd
            }
        }

        // 2. Companion .mdd archives (dict.mdd, dict.1.mdd, ...)
        foreach (var mdd in dict.MddReaders)
        {
            try
            {
                byte[]? bytes = mdd.ReadResource(cleanRelative);
                if (bytes is not null)
                {
                    return WrapWithSpeexTranscodeIfNeeded(cleanRelative, bytes);
                }
            }
            catch
            {
                // Try next mdd
            }
        }

        return null;
    }

    private static ResourcePayload WrapWithSpeexTranscodeIfNeeded(string relativePath, byte[] rawBytes)
    {
        string mime = HtmlResourceRewriter.GuessMimeType(relativePath);
        bool isSpeex = mime == "audio/speex" ||
            mime == "audio/x-speex" ||
            OggSpeexDecoder.IsOggSpeex(rawBytes);

        if (isSpeex)
        {
            byte[]? wav = OggSpeexDecoder.DecodeToWav(rawBytes);
            if (wav is not null)
            {
                return new ResourcePayload("audio/wav", wav);
            }
        }

        return new ResourcePayload(mime, rawBytes);
    }

    private static string? FindExternalFile(string folderPath, string relativePath)
    {
        try
        {
            string fullFolder = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar);
            string candidate = Path.GetFullPath(Path.Combine(fullFolder, normalizedRel));

            if (!candidate.StartsWith(fullFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !candidate.Equals(fullFolder, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return File.Exists(candidate) ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    private List<LoadedDictionaryInfo> ReloadFromDiskInternal(CancellationToken cancellationToken)
    {
        CloseLoadedDictsLocked();

        List<string> roots;
        lock (_scanFolders)
        {
            roots = _scanFolders.ToList();
        }

        var discoveredMdx = new List<(string Root, string FilePath)>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;

            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MatchCasing = MatchCasing.CaseInsensitive
                };

                foreach (var file in Directory.EnumerateFiles(root, "*.mdx", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string full = Path.GetFullPath(file);
                    if (seenFiles.Add(full))
                    {
                        discoveredMdx.Add((root, full));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Skip unreadable folders
            }
        }

        discoveredMdx.Sort((a, b) => string.Compare(
            Path.GetFileName(a.FilePath),
            Path.GetFileName(b.FilePath),
            StringComparison.OrdinalIgnoreCase));

        for (int index = 0; index < discoveredMdx.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (root, mdxPath) = discoveredMdx[index];

            MdictReader? reader;
            try
            {
                reader = new MdictReader(mdxPath, isMdd: false);
            }
            catch
            {
                continue;
            }

            string folder = Path.GetDirectoryName(mdxPath) ?? root;
            string baseName = Path.GetFileNameWithoutExtension(mdxPath);
            string relPath = Path.GetRelativePath(root, mdxPath);
            string id = BuildStableDictId(mdxPath);

            // Pair companion .mdd files: <base>.mdd, <base>.1.mdd, <base>.2.mdd, ...
            var mddReaders = new List<MdictReader>();
            var cssFiles = new List<string>();
            bool isDirectlyInRoot = Path.GetFullPath(folder).TrimEnd('\\')
                .Equals(Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

            try
            {
                var siblingFiles = Directory.GetFiles(folder);
                Array.Sort(siblingFiles, StringComparer.OrdinalIgnoreCase);

                foreach (var sib in siblingFiles)
                {
                    string ext = Path.GetExtension(sib);
                    string sibBase = Path.GetFileNameWithoutExtension(sib);

                    if (ext.Equals(".mdd", StringComparison.OrdinalIgnoreCase) &&
                        (sibBase.Equals(baseName, StringComparison.OrdinalIgnoreCase) ||
                         sibBase.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase)))
                    {
                        try
                        {
                            mddReaders.Add(new MdictReader(sib, isMdd: true));
                        }
                        catch
                        {
                            // Ignore malformed companion .mdd
                        }
                    }
                    else if (ext.Equals(".css", StringComparison.OrdinalIgnoreCase) &&
                             (!isDirectlyInRoot || sibBase.Equals(baseName, StringComparison.OrdinalIgnoreCase)))
                    {
                        cssFiles.Add(Path.GetFileName(sib));
                    }
                }
            }
            catch
            {
                // Ignore sibling enumeration errors
            }

            long fileSize = 0;
            try { fileSize = new FileInfo(mdxPath).Length; } catch { }

            _loadedDicts[id] = new LoadedDict
            {
                Id = id,
                MdxPath = mdxPath,
                RelativePath = relPath,
                FolderPath = folder,
                Reader = reader,
                MddReaders = mddReaders,
                CssFileNames = cssFiles,
                FileSizeBytes = fileSize
            };
        }

        _snapshot = new Dictionary<string, LoadedDict>(_loadedDicts, StringComparer.OrdinalIgnoreCase);
        RebuildOrderedSnapshotLocked();
        return BuildInfoListLocked();
    }

    private void RebuildOrderedSnapshotLocked()
    {
        List<string> preferredOrder;
        lock (_orderedIds)
        {
            preferredOrder = _orderedIds.ToList();
        }

        var ordered = new List<LoadedDict>(_loadedDicts.Count);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in preferredOrder)
        {
            if (_loadedDicts.TryGetValue(id, out var dict) && added.Add(dict.Id))
            {
                ordered.Add(dict);
            }
        }

        foreach (var dict in _loadedDicts.Values
                     .Where(d => !added.Contains(d.Id))
                     .OrderBy(d => Path.GetFileName(d.MdxPath), StringComparer.OrdinalIgnoreCase))
        {
            ordered.Add(dict);
        }

        _orderedSnapshot = ordered;
    }

    private static string BuildStableDictId(string fullPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant()));
        return "dict_" + Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
    }

    private List<LoadedDictionaryInfo> BuildInfoListLocked()
    {
        HashSet<string> disabled;
        lock (_disabledIds)
        {
            disabled = new HashSet<string>(_disabledIds, StringComparer.OrdinalIgnoreCase);
        }

        return _orderedSnapshot.Select(d => new LoadedDictionaryInfo(
            Id: d.Id,
            Title: d.Reader.Title,
            FileName: Path.GetFileName(d.MdxPath),
            RelativePath: d.RelativePath,
            FullPath: d.MdxPath,
            EntryCount: d.Reader.EntryCount,
            FileSizeBytes: d.FileSizeBytes,
            HasMdd: d.MddReaders.Count > 0,
            HasExternalCss: d.CssFileNames.Count > 0,
            Enabled: !disabled.Contains(d.Id))).ToList();
    }

    private string BuildGoldenDictHtml(
        string query,
        List<DictionaryHit> hits,
        IReadOnlyDictionary<string, LoadedDict> snap,
        bool darkMode)
    {
        string host = BaseUrl.TrimEnd('/');
        string htmlClass = darkMode ? """ class="eread-dark" """ : string.Empty;
        var sb = new StringBuilder(4096);
        sb.Append($$"""
            <!DOCTYPE html>
            <html{{htmlClass}}>
            <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <style>
              * { box-sizing: border-box; }
              body {
                margin: 0;
                padding: 6px 8px 18px 8px;
                background: #F8FAFC;
                color: #1E293B;
                font-family: "Segoe UI", "Microsoft YaHei UI", -apple-system, BlinkMacSystemFont, sans-serif;
                font-size: 14px;
                line-height: 1.55;
                word-wrap: break-word;
                overflow-wrap: anywhere;
              }
              .gd-card {
                background: #FFFFFF;
                border: 1px solid #E2E8F0;
                border-radius: 6px;
                margin-bottom: 6px;
                overflow: hidden;
                box-shadow: 0 1px 2px rgba(15, 23, 42, 0.04);
              }
              .gd-header {
                display: flex !important;
                align-items: center !important;
                justify-content: space-between !important;
                margin: 0 !important;
                padding: 3px 8px !important;
                min-height: 0 !important;
                background: #F1F5F9;
                border-bottom: 1px solid #E2E8F0;
                font-size: 11px !important;
                line-height: 1.3 !important;
                font-weight: 600;
                color: #475569;
                cursor: pointer;
                user-select: none;
              }
              .gd-header-title {
                margin: 0 !important;
                padding: 0 !important;
                font-size: inherit !important;
                line-height: inherit !important;
                white-space: nowrap;
                overflow: hidden;
                text-overflow: ellipsis;
              }
              .gd-header-toggle {
                margin: 0 0 0 6px !important;
                padding: 0 !important;
                color: #94A3B8;
                font-size: 10px !important;
                line-height: 1 !important;
                flex-shrink: 0;
              }
              .gd-badge {
                font-size: 10px !important;
                line-height: 1.2 !important;
                padding: 1px 5px !important;
                border-radius: 4px;
                background: #FEF3C7;
                color: #92400E;
                margin-left: 6px !important;
                font-weight: 500;
              }
              .gd-body {
                padding: 8px 10px;
                overflow-x: auto;
              }
              .gd-body img { max-width: 100%; height: auto; }
              .gd-entry-sep {
                border: 0;
                border-top: 1px dashed #CBD5E1;
                margin: 6px 0;
              }
              .gd-collapsed .gd-header { border-bottom: none; }
              .gd-collapsed .gd-body { display: none; }
              a { color: #2563EB; text-decoration: none; }
              /* Eread Dark Mode for offline MDX dictionaries */
              html.eread-dark {
                color-scheme: dark;
              }
              html.eread-dark body {
                background: #0F172A !important;
                color: #E2E8F0 !important;
              }
              html.eread-dark .gd-card {
                background: #1F1F1F !important;
                border-color: #334155 !important;
                box-shadow: 0 1px 3px rgba(0, 0, 0, 0.35) !important;
              }
              html.eread-dark .gd-header {
                background: #1E293B !important;
                border-bottom-color: #334155 !important;
                color: #CBD5E1 !important;
              }
              html.eread-dark .gd-header-toggle {
                color: #94A3B8 !important;
              }
              html.eread-dark .gd-badge {
                background: #451A03 !important;
                color: #FCD34D !important;
              }
              html.eread-dark .gd-body {
                background: #FFFFFF !important;
                color: #1E293B;
                filter: invert(0.88) hue-rotate(180deg);
              }
              html.eread-dark .gd-body img,
              html.eread-dark .gd-body video {
                filter: invert(1) hue-rotate(180deg);
              }
            </style>
            """);

        // Include external CSS files for matched dictionaries
        var includedCss = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in hits)
        {
            if (!snap.TryGetValue(hit.DictId, out var dict)) continue;
            foreach (var cssName in dict.CssFileNames)
            {
                string url = $"{host}/d/{dict.Id}/{Uri.EscapeDataString(cssName)}";
                if (includedCss.Add(url))
                {
                    sb.Append($"""<link rel="stylesheet" href="{url}" />""");
                }
            }
        }

        sb.Append("</head><body>");

        for (int idx = 0; idx < hits.Count; idx++)
        {
            var hit = hits[idx];
            string dictPrefix = $"{host}/d/{hit.DictId}/";
            sb.Append($"""<section class="gd-card" id="gd-dict-{idx}">""");
            sb.Append("""<div class="gd-header" onclick="this.parentElement.classList.toggle('gd-collapsed')">""");
            sb.Append("""<span class="gd-header-title">""");
            sb.Append(WebUtility.HtmlEncode(hit.DictTitle));
            if (hit.IsLemmaMatch && !hit.MatchedWord.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append($"""<span class="gd-badge">原形: {WebUtility.HtmlEncode(hit.MatchedWord)}</span>""");
            }
            sb.Append("</span>");
            sb.Append("""<span class="gd-header-toggle">▾</span>""");
            sb.Append("</div>");
            sb.Append("""<div class="gd-body">""");

            for (int entryIdx = 0; entryIdx < hit.Entries.Count; entryIdx++)
            {
                if (entryIdx > 0) sb.Append("""<hr class="gd-entry-sep" />""");
                string rewritten = HtmlResourceRewriter.RewriteEntryResourceUrls(
                    hit.Entries[entryIdx].Html,
                    dictPrefix,
                    hit.DictId);
                sb.Append(rewritten);
            }

            sb.Append("</div></section>");
        }

        // Desktop WebView2 helper script:
        // 1. Intercepts sound:// and entry:// anchor clicks reliably via HTML5 <audio> or postMessage
        // 2. Streams text selections, right-click menu summon, and context paragraphs to the native 7-button highlight card
        sb.Append("""
            <script>
            (function() {
              var baseOrigin = window.location.origin;
              var activeAudio = null;

              function post(obj) {
                try {
                  if (window.chrome && window.chrome.webview) {
                    window.chrome.webview.postMessage(obj);
                  }
                } catch (e) {}
              }

              window.__ereadClearSelection = function() {
                try {
                  var sel = window.getSelection();
                  if (sel) sel.removeAllRanges();
                } catch (e) {}
              };

              function toSoundHttpUrl(soundHref) {
                var raw = soundHref.replace(/^sound:\/\//i, '').replace(/^\/+/, '');
                if (!raw) return null;
                var slashIdx = raw.indexOf('/');
                if (slashIdx > 0 && raw.indexOf('dict_') === 0) {
                  return baseOrigin + '/d/' + raw.substring(0, slashIdx) + '/' + raw.substring(slashIdx + 1);
                }
                return baseOrigin + '/' + raw;
              }

              window.__ereadPlayAudioUrl = function(url) {
                try {
                  var httpUrl = /^sound:\/\//i.test(url) ? toSoundHttpUrl(url) : url;
                  if (!httpUrl) return false;
                  if (activeAudio) {
                    try { activeAudio.pause(); } catch (e) {}
                  }
                  activeAudio = new Audio(httpUrl);
                  var p = activeAudio.play();
                  if (p && p.catch) { p.catch(function() {}); }
                  return true;
                } catch (e) {
                  return false;
                }
              };

              document.addEventListener('click', function(e) {
                var a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
                if (!a) return;
                var href = (a.getAttribute('href') || '').trim();
                if (/^sound:\/\//i.test(href)) {
                  e.preventDefault();
                  e.stopPropagation();
                  window.__ereadPlayAudioUrl(href);
                } else if (/^entry:\/\//i.test(href)) {
                  e.preventDefault();
                  e.stopPropagation();
                  var target = decodeURIComponent(href.substring(8)).split('#')[0].trim();
                  if (target) {
                    post({ type: 'lookup', word: target });
                  }
                }
              }, true);

              function getBlockAncestor(node) {
                var el = node && node.nodeType === 3 ? node.parentElement : node;
                while (el && el !== document.body) {
                  var tag = (el.tagName || '').toUpperCase();
                  if (tag === 'P' || tag === 'LI' || tag === 'DIV' || tag === 'BLOCKQUOTE' || tag === 'DD' || tag === 'TD') {
                    var txt = (el.innerText || el.textContent || '').trim();
                    if (txt.length >= 20) return el;
                  }
                  el = el.parentElement;
                }
                return document.body;
              }

              function extractContext(range, selectedText) {
                try {
                  var block = getBlockAncestor(range.startContainer);
                  var full = (block.innerText || block.textContent || '').replace(/\s+/g, ' ').trim();
                  if (!full) return '';
                  if (full.length <= 560) return full;
                  var cleanSel = (selectedText || '').replace(/\s+/g, ' ').trim();
                  var idx = cleanSel ? full.toLowerCase().indexOf(cleanSel.toLowerCase()) : -1;
                  if (idx < 0) return full.slice(0, 520);
                  var lo = Math.max(0, idx - 240);
                  var hi = Math.min(full.length, idx + cleanSel.length + 240);
                  while (lo > 0 && !/\s/.test(full[lo])) lo++;
                  while (hi < full.length && !/\s/.test(full[hi - 1])) hi--;
                  return full.slice(lo, hi).trim();
                } catch (e) {
                  return '';
                }
              }

              function getRangeRect(range) {
                try {
                  var r = range.getBoundingClientRect();
                  if (r && (r.width > 0 || r.height > 0)) {
                    return { left: r.left, top: r.top, right: r.right, bottom: r.bottom };
                  }
                  var rects = range.getClientRects();
                  if (rects && rects.length > 0) {
                    var f = rects[0];
                    return { left: f.left, top: f.top, right: f.right, bottom: f.bottom };
                  }
                } catch (e) {}
                return { left: 80, top: 80, right: 160, bottom: 105 };
              }

              function readCurrentSelection() {
                var sel = window.getSelection ? window.getSelection() : null;
                if (!sel || sel.isCollapsed || sel.rangeCount === 0) return null;
                var text = (sel.toString() || '').trim();
                if (!text) return null;
                var range = sel.getRangeAt(0);
                var isWord = /^[A-Za-z][A-Za-z'\u2019-]*$/.test(text) && text.length <= 42;
                return {
                  text: text,
                  context: extractContext(range, text),
                  isWord: isWord,
                  rect: getRangeRect(range)
                };
              }

              document.addEventListener('mouseup', function(e) {
                if (e.button !== 0) return;
                setTimeout(function() {
                  var info = readCurrentSelection();
                  if (!info) {
                    post({ type: 'clearSelection' });
                    return;
                  }
                  post({
                    type: 'selection',
                    text: info.text,
                    context: info.context,
                    isWord: info.isWord,
                    rect: info.rect
                  });
                }, 15);
              });

              document.addEventListener('contextmenu', function(e) {
                var info = readCurrentSelection();
                if (info) {
                  e.preventDefault();
                  post({
                    type: 'rightClick',
                    text: info.text,
                    context: info.context,
                    isWord: info.isWord,
                    rect: info.rect
                  });
                }
              }, true);

              window.addEventListener('scroll', function() {
                var sel = window.getSelection ? window.getSelection() : null;
                if (!sel || sel.rangeCount === 0 || sel.isCollapsed) return;
                post({ type: 'selectionRect', rect: getRangeRect(sel.getRangeAt(0)) });
              }, { passive: true });

              document.addEventListener('keydown', function(e) {
                if (e.key === 'Escape') {
                  window.__ereadClearSelection();
                  post({ type: 'clearSelection' });
                }
              }, true);
            })();
            </script>
            </body></html>
            """);

        return sb.ToString();
    }

    private void CloseLoadedDictsLocked()
    {
        foreach (var d in _loadedDicts.Values)
        {
            try { d.Reader.Dispose(); } catch { }
            foreach (var mdd in d.MddReaders)
            {
                try { mdd.Dispose(); } catch { }
            }
        }
        _loadedDicts.Clear();
        _snapshot = new Dictionary<string, LoadedDict>(StringComparer.OrdinalIgnoreCase);
        _orderedSnapshot = Array.Empty<LoadedDict>();
        InvalidateLookupCache();
    }

    public void Dispose()
    {
        _mutex.Wait();
        try
        {
            CloseLoadedDictsLocked();
        }
        finally
        {
            _mutex.Release();
            _mutex.Dispose();
        }
    }
}

