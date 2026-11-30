using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using EreadWindows.Core.Models;

namespace EreadWindows.Core.Dict;

/// <summary>
/// Pure-C# lazy reader for MDict .mdx (dictionary text/HTML) and .mdd (media/CSS/JS)
/// files supporting both v1.2 and v2.0 formats, RIPEMD-128 key-index decryption (Encrypted="2"),
/// Zlib/LZO1X decompression, StyleSheet expansion, and @@@LINK= redirect resolution.
/// </summary>
public sealed class MdictReader : IDisposable
{
    private const int KeyBlockCacheLimit = 24;
    private const int RecordBlockCacheLimit = 12;
    private const int MaxRedirectDepth = 5;
    private const string LinkPrefix = "@@@LINK=";

    private static readonly Regex AttrRegex = new(
        @"([A-Za-z0-9_:-]+)\s*=\s*""([^""]*)""",
        RegexOptions.Compiled);

    static MdictReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private sealed record KeyBlockMeta(
        int Index,
        int NumEntries,
        string FirstKey,
        string LastKey,
        long FileOffset,
        int CompSize,
        int DecompSize
    );

    private sealed record ParsedKeyEntry(
        string Key,
        long RecordOffset,
        long RecordEnd
    );

    private sealed class SimpleLruCache<TKey, TValue> where TKey : notnull
    {
        private readonly int _capacity;
        private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map = new();
        private readonly LinkedList<(TKey Key, TValue Value)> _list = new();

        public SimpleLruCache(int capacity) => _capacity = capacity;

        public bool TryGetValue(TKey key, out TValue value)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _list.Remove(node);
                _list.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
            value = default!;
            return false;
        }

        public void Put(TKey key, TValue value)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _list.Remove(existing);
                existing.Value = (key, value);
                _list.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<(TKey, TValue)>((key, value));
            _list.AddFirst(node);
            _map[key] = node;

            while (_map.Count > _capacity && _list.Last is not null)
            {
                var last = _list.Last;
                _list.RemoveLast();
                _map.Remove(last.Value.Key);
            }
        }

        public void Clear()
        {
            _map.Clear();
            _list.Clear();
        }
    }

    private readonly object _lock = new();
    private readonly FileStream _stream;
    private bool _disposed;

    public string FilePath { get; }
    public bool IsMdd { get; }
    public IReadOnlyDictionary<string, string> HeaderAttributes { get; }
    public string Title { get; }
    public string Description { get; }
    public float EngineVersion { get; }
    public long EntryCount { get; }

    private readonly bool _isV2;
    private readonly int _numberWidth;
    private readonly Encoding _encoding;
    private readonly bool _isUtf16;
    private readonly int _encryptedFlags;
    private readonly bool _stripKeyEnabled;
    private readonly bool _caseSensitive;
    private readonly Dictionary<string, (string StartTag, string EndTag)> _styleSheet;

    private readonly List<KeyBlockMeta> _keyBlocks;
    private readonly long[] _recCompOffsets;
    private readonly int[] _recCompSizes;
    private readonly long[] _recDecompOffsets;
    private readonly int[] _recDecompSizes;
    private readonly long _totalRecordDecompSize;

    private readonly SimpleLruCache<int, List<ParsedKeyEntry>> _keyBlockCache = new(KeyBlockCacheLimit);
    private readonly SimpleLruCache<int, byte[]> _recordBlockCache = new(RecordBlockCacheLimit);

    public MdictReader(string filePath, bool? isMdd = null)
    {
        FilePath = filePath;
        IsMdd = isMdd ?? Path.GetExtension(filePath).Equals(".mdd", StringComparison.OrdinalIgnoreCase);

        _stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        try
        {
            // 1. Parse Header Section
            int headerByteLen = ReadInt32Be(_stream);
            if (headerByteLen < 2 || headerByteLen > 8 * 1024 * 1024)
            {
                throw new ArgumentException($"无效的 MDict 文件头长度: {headerByteLen}");
            }

            byte[] headerBytes = ReadFully(_stream, headerByteLen);
            // Skip 4-byte little-endian header Adler32 checksum
            _stream.Seek(4, SeekOrigin.Current);

            string headerXml = Encoding.Unicode.GetString(headerBytes).TrimEnd('\0');
            var attrs = ParseHeaderAttributes(headerXml);
            HeaderAttributes = attrs;

            EngineVersion = attrs.TryGetValue("GeneratedByEngineVersion", out var verStr) &&
                float.TryParse(verStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedVer)
                ? parsedVer
                : 2.0f;
            _isV2 = EngineVersion >= 2.0f;
            _numberWidth = _isV2 ? 8 : 4;

            attrs.TryGetValue("Encrypted", out var encRaw);
            string encNorm = encRaw?.Trim().ToLowerInvariant() ?? string.Empty;
            _encryptedFlags = encNorm switch
            {
                "" or "no" or "0" => 0,
                "yes" or "1" => 1,
                _ => int.TryParse(encNorm, out var flags) ? flags : 0
            };

            if ((_encryptedFlags & 1) != 0)
            {
                throw new InvalidOperationException("该词典启用了注册码加密（Encrypted=1），暂不支持读取");
            }

            attrs.TryGetValue("Encoding", out var encAttr);
            _encoding = IsMdd ? Encoding.Unicode : ResolveEncoding(encAttr);
            _isUtf16 = _encoding.CodePage is 1200 or 1201;

            attrs.TryGetValue("StripKey", out var stripKeyAttr);
            _stripKeyEnabled = !IsMdd && !string.Equals(stripKeyAttr, "No", StringComparison.OrdinalIgnoreCase);

            attrs.TryGetValue("KeyCaseSensitive", out var caseAttr);
            _caseSensitive = string.Equals(caseAttr, "Yes", StringComparison.OrdinalIgnoreCase);

            attrs.TryGetValue("Title", out var rawTitleAttr);
            string rawTitle = rawTitleAttr?.Trim() ?? string.Empty;
            Title = string.IsNullOrWhiteSpace(rawTitle) ||
                rawTitle.Equals("Title (No HTML code allowed)", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(filePath)
                : rawTitle;

            attrs.TryGetValue("Description", out var descAttr);
            Description = descAttr?.Trim() ?? string.Empty;

            attrs.TryGetValue("StyleSheet", out var styleAttr);
            _styleSheet = ParseStyleSheet(styleAttr ?? string.Empty);

            // 2. Parse Key Section Header
            long numKeyBlocks;
            long numEntries;
            long keyBlockInfoDecompSize;
            long keyBlockInfoCompSize;
            long keyBlocksTotalSize;

            if (_isV2)
            {
                byte[] keyHeader = ReadFully(_stream, 40);
                // Skip 4-byte key header checksum
                _stream.Seek(4, SeekOrigin.Current);
                numKeyBlocks = BinaryPrimitives.ReadInt64BigEndian(keyHeader.AsSpan(0, 8));
                numEntries = BinaryPrimitives.ReadInt64BigEndian(keyHeader.AsSpan(8, 8));
                keyBlockInfoDecompSize = BinaryPrimitives.ReadInt64BigEndian(keyHeader.AsSpan(16, 8));
                keyBlockInfoCompSize = BinaryPrimitives.ReadInt64BigEndian(keyHeader.AsSpan(24, 8));
                keyBlocksTotalSize = BinaryPrimitives.ReadInt64BigEndian(keyHeader.AsSpan(32, 8));
            }
            else
            {
                byte[] keyHeader = ReadFully(_stream, 16);
                numKeyBlocks = BinaryPrimitives.ReadUInt32BigEndian(keyHeader.AsSpan(0, 4));
                numEntries = BinaryPrimitives.ReadUInt32BigEndian(keyHeader.AsSpan(4, 4));
                keyBlockInfoCompSize = BinaryPrimitives.ReadUInt32BigEndian(keyHeader.AsSpan(8, 4));
                keyBlockInfoDecompSize = keyBlockInfoCompSize;
                keyBlocksTotalSize = BinaryPrimitives.ReadUInt32BigEndian(keyHeader.AsSpan(12, 4));
            }

            EntryCount = numEntries;

            // 3. Parse Key Block Info
            byte[] keyBlockInfoRaw = ReadFully(_stream, checked((int)keyBlockInfoCompSize));
            long keyBlocksStartPos = _stream.Position;

            byte[] keyBlockInfoBytes;
            if (_isV2)
            {
                byte[] decrypted = (_encryptedFlags & 2) != 0
                    ? DecryptKeyBlockInfo(keyBlockInfoRaw)
                    : keyBlockInfoRaw;
                keyBlockInfoBytes = DecompressBlock(decrypted, checked((int)keyBlockInfoDecompSize));
            }
            else
            {
                keyBlockInfoBytes = keyBlockInfoRaw;
            }

            _keyBlocks = ParseKeyBlockInfo(
                keyBlockInfoBytes,
                checked((int)numKeyBlocks),
                keyBlocksStartPos);

            // 4. Seek to Record Section and parse Record Block Index
            _stream.Seek(keyBlocksStartPos + keyBlocksTotalSize, SeekOrigin.Begin);
            int numRecordBlocks;
            int recordIndexSize;

            if (_isV2)
            {
                byte[] recHeader = ReadFully(_stream, 32);
                numRecordBlocks = checked((int)BinaryPrimitives.ReadInt64BigEndian(recHeader.AsSpan(0, 8)));
                // recHeader[8..16] = numEntries
                recordIndexSize = checked((int)BinaryPrimitives.ReadInt64BigEndian(recHeader.AsSpan(16, 8)));
                // recHeader[24..32] = recordBlocksTotalSize
            }
            else
            {
                byte[] recHeader = ReadFully(_stream, 16);
                numRecordBlocks = BinaryPrimitives.ReadInt32BigEndian(recHeader.AsSpan(0, 4));
                // recHeader[4..8] = numEntries
                recordIndexSize = BinaryPrimitives.ReadInt32BigEndian(recHeader.AsSpan(8, 4));
                // recHeader[12..16] = recordBlocksTotalSize
            }

            byte[] recIndexBytes = ReadFully(_stream, recordIndexSize);
            long recordDataStartPos = _stream.Position;

            _recCompOffsets = new long[numRecordBlocks];
            _recCompSizes = new int[numRecordBlocks];
            _recDecompOffsets = new long[numRecordBlocks];
            _recDecompSizes = new int[numRecordBlocks];

            int cursor = 0;
            long curCompOffset = recordDataStartPos;
            long curDecompOffset = 0;
            for (int i = 0; i < numRecordBlocks; i++)
            {
                int cSize = checked((int)ReadUnsignedNumber(recIndexBytes, ref cursor));
                int dSize = checked((int)ReadUnsignedNumber(recIndexBytes, ref cursor));
                _recCompOffsets[i] = curCompOffset;
                _recCompSizes[i] = cSize;
                _recDecompOffsets[i] = curDecompOffset;
                _recDecompSizes[i] = dSize;
                curCompOffset += cSize;
                curDecompOffset += dSize;
            }

            _totalRecordDecompSize = curDecompOffset;
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    public List<MdictEntryMatch> LookupWord(string word)
    {
        if (IsMdd)
        {
            throw new InvalidOperationException("LookupWord is only supported on .mdx files");
        }

        string query = word.Trim();
        if (query.Length == 0 || _keyBlocks.Count == 0)
        {
            return new List<MdictEntryMatch>();
        }

        lock (_lock)
        {
            if (_disposed) return new List<MdictEntryMatch>();
            return LookupInternal(query, depth: 0, new HashSet<string>(StringComparer.Ordinal));
        }
    }

    public List<string> SuggestWords(string query, int limit = 8)
    {
        if (IsMdd || string.IsNullOrWhiteSpace(query) || _keyBlocks.Count == 0)
        {
            return new List<string>();
        }

        string lower = query.Trim().ToLowerInvariant();
        string stripped = StripForCompare(query);

        lock (_lock)
        {
            if (_disposed) return new List<string>();

            int blockIdx = Math.Clamp(
                FindCandidateBlockIndex(query, _stripKeyEnabled),
                0,
                _keyBlocks.Count - 1);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var candidates = new List<string>(limit);
            int startBlock = Math.Max(0, blockIdx - 1);
            int endBlock = Math.Min(_keyBlocks.Count - 1, blockIdx + 1);

            for (int b = startBlock; b <= endBlock; b++)
            {
                var entries = LoadKeyBlock(b);
                foreach (var entry in entries)
                {
                    string kLower = entry.Key.ToLowerInvariant();
                    if (kLower.StartsWith(lower, StringComparison.Ordinal) ||
                        (stripped.Length >= 2 && StripForCompare(entry.Key).StartsWith(stripped, StringComparison.Ordinal)))
                    {
                        if (seen.Add(entry.Key))
                        {
                            candidates.Add(entry.Key);
                            if (candidates.Count >= limit)
                            {
                                return candidates;
                            }
                        }
                    }
                }
            }

            return candidates;
        }
    }

    public byte[]? ReadResource(string resourcePath)
    {
        if (!IsMdd)
        {
            throw new InvalidOperationException("ReadResource is only supported on .mdd files");
        }

        if (string.IsNullOrWhiteSpace(resourcePath) || _keyBlocks.Count == 0)
        {
            return null;
        }

        string normalized = NormalizeMddKey(resourcePath);
        string withoutLeadingSlash = normalized.TrimStart('\\');

        lock (_lock)
        {
            if (_disposed) return null;

            var matches = FindMatchingEntries(normalized);
            if (matches.Count > 0)
            {
                var entry = matches[0];
                return ReadRecordBytes(entry.RecordOffset, entry.RecordEnd);
            }

            if (!string.Equals(withoutLeadingSlash, normalized, StringComparison.Ordinal))
            {
                matches = FindMatchingEntries(withoutLeadingSlash);
                if (matches.Count > 0)
                {
                    var entry = matches[0];
                    return ReadRecordBytes(entry.RecordOffset, entry.RecordEnd);
                }
            }

            return null;
        }
    }

    private List<MdictEntryMatch> LookupInternal(string query, int depth, HashSet<string> visited)
    {
        if (depth > MaxRedirectDepth)
        {
            return new List<MdictEntryMatch>();
        }

        string visitKey = query.ToLowerInvariant();
        if (!visited.Add(visitKey))
        {
            return new List<MdictEntryMatch>();
        }

        var entries = FindMatchingEntries(query);
        if (entries.Count == 0)
        {
            return new List<MdictEntryMatch>();
        }

        var results = new List<MdictEntryMatch>(entries.Count);
        foreach (var entry in entries)
        {
            byte[] rawBytes = ReadRecordBytes(entry.RecordOffset, entry.RecordEnd);
            string rawText = DecodeRecordText(rawBytes);
            string trimmed = rawText.Trim();
            if (trimmed.StartsWith(LinkPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rest = trimmed.Substring(LinkPrefix.Length);
                int nlIdx = rest.IndexOfAny(['\r', '\n']);
                string target = (nlIdx >= 0 ? rest.Substring(0, nlIdx) : rest).Trim();
                if (target.Length > 0)
                {
                    var redirected = LookupInternal(target, depth + 1, visited);
                    if (redirected.Count > 0)
                    {
                        results.AddRange(redirected);
                        continue;
                    }
                }
            }

            string html = _styleSheet.Count > 0 ? ApplyStyleSheet(rawText) : rawText;
            results.Add(new MdictEntryMatch(entry.Key, html));
        }

        return results;
    }

    private List<ParsedKeyEntry> FindMatchingEntries(string query)
    {
        string exactLower = query.Trim().ToLowerInvariant();
        string queryStripped = StripForCompare(query);

        // Pass 1: binary search using dictionary's configured key comparator
        int idx1 = FindCandidateBlockIndex(query, _stripKeyEnabled);
        var found1 = CollectMatchesAroundBlock(idx1, exactLower, queryStripped);
        if (found1.Count > 0)
        {
            return found1;
        }

        // Pass 2: fallback binary search with flipped StripKey setting
        int idx2 = FindCandidateBlockIndex(query, !_stripKeyEnabled);
        if (idx2 != idx1)
        {
            var found2 = CollectMatchesAroundBlock(idx2, exactLower, queryStripped);
            if (found2.Count > 0)
            {
                return found2;
            }
        }

        return new List<ParsedKeyEntry>();
    }

    private List<ParsedKeyEntry> CollectMatchesAroundBlock(
        int centerIdx,
        string exactLower,
        string queryStripped)
    {
        if (_keyBlocks.Count == 0)
        {
            return new List<ParsedKeyEntry>();
        }

        int clamped = Math.Clamp(centerIdx, 0, _keyBlocks.Count - 1);
        var exactMatches = new List<ParsedKeyEntry>();
        var strippedMatches = new List<ParsedKeyEntry>();

        int startBlock = Math.Max(0, clamped - 1);
        int endBlock = Math.Min(_keyBlocks.Count - 1, clamped + 1);

        for (int b = startBlock; b <= endBlock; b++)
        {
            var entries = LoadKeyBlock(b);
            foreach (var e in entries)
            {
                string kLower = e.Key.Trim().ToLowerInvariant();
                if (string.Equals(kLower, exactLower, StringComparison.Ordinal))
                {
                    exactMatches.Add(e);
                }
                else if (!IsMdd &&
                    exactMatches.Count == 0 &&
                    queryStripped.Length > 0 &&
                    string.Equals(StripForCompare(e.Key), queryStripped, StringComparison.Ordinal))
                {
                    strippedMatches.Add(e);
                }
            }
        }

        // Walk forward for additional homographs across block boundary
        if (exactMatches.Count > 0 && endBlock + 1 < _keyBlocks.Count)
        {
            int nextB = endBlock + 1;
            while (nextB < _keyBlocks.Count)
            {
                var entries = LoadKeyBlock(nextB);
                bool addedAny = false;
                foreach (var e in entries)
                {
                    if (string.Equals(e.Key.Trim().ToLowerInvariant(), exactLower, StringComparison.Ordinal))
                    {
                        exactMatches.Add(e);
                        addedAny = true;
                    }
                    else
                    {
                        break;
                    }
                }
                if (!addedAny) break;
                nextB++;
            }
        }

        return exactMatches.Count > 0 ? exactMatches : strippedMatches;
    }

    private int FindCandidateBlockIndex(string query, bool useStripped)
    {
        int lo = 0;
        int hi = _keyBlocks.Count - 1;
        string qNorm = NormalizeForSort(query, useStripped);

        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            var meta = _keyBlocks[mid];
            string firstNorm = NormalizeForSort(meta.FirstKey, useStripped);
            string lastNorm = NormalizeForSort(meta.LastKey, useStripped);

            if (string.CompareOrdinal(qNorm, firstNorm) < 0)
            {
                hi = mid - 1;
            }
            else if (string.CompareOrdinal(qNorm, lastNorm) > 0)
            {
                lo = mid + 1;
            }
            else
            {
                return mid;
            }
        }

        return Math.Clamp(lo, 0, _keyBlocks.Count - 1);
    }

    private List<ParsedKeyEntry> LoadKeyBlock(int blockIndex)
    {
        if (_keyBlockCache.TryGetValue(blockIndex, out var cached))
        {
            return cached;
        }

        var meta = _keyBlocks[blockIndex];
        _stream.Seek(meta.FileOffset, SeekOrigin.Begin);
        byte[] compressed = ReadFully(_stream, meta.CompSize);

        byte[] decompressed = DecompressBlock(compressed, meta.DecompSize);
        int cursor = 0;

        var rawKeys = new List<(long RecOffset, string Key)>(Math.Max(meta.NumEntries, 1));
        while (decompressed.Length - cursor >= _numberWidth)
        {
            long recOffset = ReadUnsignedNumber(decompressed, ref cursor);
            string keyStr = ReadNullTerminatedString(decompressed, ref cursor);
            rawKeys.Add((recOffset, keyStr));
            if (meta.NumEntries > 0 && rawKeys.Count >= meta.NumEntries)
            {
                break;
            }
        }

        long nextBlockFirstOffset = blockIndex + 1 < _keyBlocks.Count
            ? PeekFirstRecordOffset(blockIndex + 1)
            : _totalRecordDecompSize;

        var parsed = new List<ParsedKeyEntry>(rawKeys.Count);
        for (int i = 0; i < rawKeys.Count; i++)
        {
            var (recStart, keyStr) = rawKeys[i];
            long recEnd = i + 1 < rawKeys.Count
                ? rawKeys[i + 1].RecOffset
                : nextBlockFirstOffset;

            parsed.Add(new ParsedKeyEntry(
                keyStr,
                recStart,
                Math.Max(recEnd, recStart)));
        }

        _keyBlockCache.Put(blockIndex, parsed);
        return parsed;
    }

    private long PeekFirstRecordOffset(int blockIndex)
    {
        if (_keyBlockCache.TryGetValue(blockIndex, out var cached) && cached.Count > 0)
        {
            return cached[0].RecordOffset;
        }

        var meta = _keyBlocks[blockIndex];
        _stream.Seek(meta.FileOffset, SeekOrigin.Begin);
        byte[] compressed = ReadFully(_stream, meta.CompSize);
        byte[] decompressed = DecompressBlock(compressed, meta.DecompSize);
        if (decompressed.Length < _numberWidth)
        {
            return _totalRecordDecompSize;
        }

        int cursor = 0;
        return ReadUnsignedNumber(decompressed, ref cursor);
    }

    private byte[] ReadRecordBytes(long recordStart, long recordEnd)
    {
        long clampedStart = Math.Clamp(recordStart, 0L, _totalRecordDecompSize);
        long clampedEnd = Math.Clamp(recordEnd, clampedStart, _totalRecordDecompSize);
        int length = checked((int)(clampedEnd - clampedStart));
        if (length <= 0 || _recDecompOffsets.Length == 0)
        {
            return Array.Empty<byte>();
        }

        byte[] output = new byte[length];
        int outPos = 0;
        long curOffset = clampedStart;
        int blockIdx = FindRecordBlockIndex(curOffset);

        while (outPos < length && blockIdx < _recDecompOffsets.Length)
        {
            byte[] blockData = LoadRecordBlock(blockIdx);
            long blockStart = _recDecompOffsets[blockIdx];
            int localOffset = Math.Clamp((int)(curOffset - blockStart), 0, blockData.Length);
            int available = blockData.Length - localOffset;
            if (available <= 0)
            {
                blockIdx++;
                continue;
            }

            int toCopy = Math.Min(available, length - outPos);
            Buffer.BlockCopy(blockData, localOffset, output, outPos, toCopy);
            outPos += toCopy;
            curOffset += toCopy;
            blockIdx++;
        }

        if (outPos == length)
        {
            return output;
        }

        byte[] trimmed = new byte[outPos];
        Buffer.BlockCopy(output, 0, trimmed, 0, outPos);
        return trimmed;
    }

    private int FindRecordBlockIndex(long decompOffset)
    {
        int lo = 0;
        int hi = _recDecompOffsets.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            long start = _recDecompOffsets[mid];
            long end = start + _recDecompSizes[mid];
            if (decompOffset < start)
            {
                hi = mid - 1;
            }
            else if (decompOffset >= end)
            {
                lo = mid + 1;
            }
            else
            {
                return mid;
            }
        }

        return Math.Clamp(lo, 0, _recDecompOffsets.Length - 1);
    }

    private byte[] LoadRecordBlock(int blockIndex)
    {
        if (_recordBlockCache.TryGetValue(blockIndex, out var cached))
        {
            return cached;
        }

        _stream.Seek(_recCompOffsets[blockIndex], SeekOrigin.Begin);
        byte[] compressed = ReadFully(_stream, _recCompSizes[blockIndex]);
        byte[] decompressed = DecompressBlock(compressed, _recDecompSizes[blockIndex]);
        _recordBlockCache.Put(blockIndex, decompressed);
        return decompressed;
    }

    private List<KeyBlockMeta> ParseKeyBlockInfo(byte[] bytes, int numKeyBlocks, long keyBlocksStartPos)
    {
        int cursor = 0;
        var result = new List<KeyBlockMeta>(numKeyBlocks);
        int unitWidth = _isUtf16 ? 2 : 1;
        int textTermUnits = _isV2 ? 1 : 0;
        long curFileOffset = keyBlocksStartPos;

        for (int i = 0; i < numKeyBlocks; i++)
        {
            int blockEntries = checked((int)ReadUnsignedNumber(bytes, ref cursor));

            int firstSizeUnits;
            if (_isV2)
            {
                firstSizeUnits = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cursor, 2));
                cursor += 2;
            }
            else
            {
                firstSizeUnits = bytes[cursor++];
            }

            int firstByteLen = firstSizeUnits * unitWidth;
            string firstKey = _encoding.GetString(bytes, cursor, firstByteLen).TrimEnd('\0');
            cursor += firstByteLen + textTermUnits * unitWidth;

            int lastSizeUnits;
            if (_isV2)
            {
                lastSizeUnits = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cursor, 2));
                cursor += 2;
            }
            else
            {
                lastSizeUnits = bytes[cursor++];
            }

            int lastByteLen = lastSizeUnits * unitWidth;
            string lastKey = _encoding.GetString(bytes, cursor, lastByteLen).TrimEnd('\0');
            cursor += lastByteLen + textTermUnits * unitWidth;

            int compSize = checked((int)ReadUnsignedNumber(bytes, ref cursor));
            int decompSize = checked((int)ReadUnsignedNumber(bytes, ref cursor));

            result.Add(new KeyBlockMeta(
                i,
                blockEntries,
                firstKey,
                lastKey,
                curFileOffset,
                compSize,
                decompSize));

            curFileOffset += compSize;
        }

        return result;
    }

    private long ReadUnsignedNumber(byte[] bytes, ref int cursor)
    {
        if (_isV2)
        {
            long val = BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(cursor, 8));
            cursor += 8;
            return val;
        }

        long val32 = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(cursor, 4));
        cursor += 4;
        return val32;
    }

    private string ReadNullTerminatedString(byte[] bytes, ref int cursor)
    {
        int start = cursor;
        int limit = bytes.Length;

        if (_isUtf16)
        {
            int pos = start;
            while (pos + 1 < limit)
            {
                if (bytes[pos] == 0 && bytes[pos + 1] == 0)
                {
                    string s = _encoding.GetString(bytes, start, pos - start);
                    cursor = pos + 2;
                    return s;
                }
                pos += 2;
            }
            cursor = limit;
            return _encoding.GetString(bytes, start, limit - start);
        }
        else
        {
            int pos = start;
            while (pos < limit)
            {
                if (bytes[pos] == 0)
                {
                    string s = _encoding.GetString(bytes, start, pos - start);
                    cursor = pos + 1;
                    return s;
                }
                pos++;
            }
            cursor = limit;
            return _encoding.GetString(bytes, start, limit - start);
        }
    }

    private string DecodeRecordText(byte[] bytes)
    {
        int end = bytes.Length;
        if (_isUtf16)
        {
            while (end >= 2 && bytes[end - 1] == 0 && bytes[end - 2] == 0)
            {
                end -= 2;
            }
        }
        else
        {
            while (end > 0 && bytes[end - 1] == 0)
            {
                end--;
            }
        }

        return _encoding.GetString(bytes, 0, end);
    }

    private string ApplyStyleSheet(string raw)
    {
        if (!raw.Contains('`'))
        {
            return raw;
        }

        var sb = new StringBuilder(raw.Length + 64);
        int i = 0;
        string openEndTag = string.Empty;

        while (i < raw.Length)
        {
            if (raw[i] == '`')
            {
                int endTick = raw.IndexOf('`', i + 1);
                if (endTick > i + 1 && endTick - i <= 8)
                {
                    string key = raw.Substring(i + 1, endTick - i - 1);
                    if (_styleSheet.TryGetValue(key, out var style))
                    {
                        if (openEndTag.Length > 0)
                        {
                            sb.Append(openEndTag);
                        }
                        sb.Append(style.StartTag);
                        openEndTag = style.EndTag;
                        i = endTick + 1;
                        continue;
                    }
                }
            }

            sb.Append(raw[i]);
            i++;
        }

        if (openEndTag.Length > 0)
        {
            sb.Append(openEndTag);
        }

        return sb.ToString();
    }

    private string NormalizeForSort(string key, bool useStripped)
    {
        if (IsMdd) return key.ToLowerInvariant();
        if (useStripped) return StripForCompare(key);
        return _caseSensitive ? key : key.ToLowerInvariant();
    }

    private string StripForCompare(string key)
    {
        var sb = new StringBuilder(key.Length);
        foreach (char ch in key)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(_caseSensitive ? ch : char.ToLowerInvariant(ch));
            }
        }
        return sb.Length == 0 ? key.ToLowerInvariant() : sb.ToString();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _keyBlockCache.Clear();
            _recordBlockCache.Clear();
            _stream.Dispose();
        }
    }

    internal static byte[] DecryptKeyBlockInfo(byte[] compressedBlock)
    {
        if (compressedBlock.Length <= 8)
        {
            return compressedBlock;
        }

        byte[] keyInput = new byte[8];
        Buffer.BlockCopy(compressedBlock, 4, keyInput, 0, 4);
        keyInput[4] = 0x95;
        keyInput[5] = 0x36;
        keyInput[6] = 0x00;
        keyInput[7] = 0x00;
        byte[] key = Ripemd128.Digest(keyInput);

        byte[] output = (byte[])compressedBlock.Clone();
        int prev = 0x36;
        for (int i = 8; i < output.Length; i++)
        {
            int orig = output[i];
            int swapped = ((orig >> 4) | (orig << 4)) & 0xFF;
            int idx = i - 8;
            int plain = swapped ^ prev ^ (idx & 0xFF) ^ key[idx % key.Length];
            prev = orig;
            output[i] = (byte)plain;
        }

        return output;
    }

    internal static byte[] DecompressBlock(byte[] block, int expectedDecompSize)
    {
        if (block.Length < 8)
        {
            return Array.Empty<byte>();
        }

        int compType = block[0];
        switch (compType)
        {
            case 0:
            {
                int len = block.Length - 8;
                byte[] raw = new byte[len];
                Buffer.BlockCopy(block, 8, raw, 0, len);
                return raw;
            }
            case 1:
                return Lzo1xDecompressor.Decompress(block, 8, block.Length - 8, expectedDecompSize);
            case 2:
            {
                using var ms = new MemoryStream(block, 8, block.Length - 8, writable: false);
                using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
                byte[] output = new byte[Math.Max(expectedDecompSize, 1)];
                int total = 0;
                while (total < output.Length)
                {
                    int read = zlib.Read(output, total, output.Length - total);
                    if (read == 0) break;
                    total += read;
                }
                if (total == output.Length)
                {
                    return output;
                }
                byte[] trimmed = new byte[total];
                Buffer.BlockCopy(output, 0, trimmed, 0, total);
                return trimmed;
            }
            default:
                throw new InvalidOperationException($"不支持的 MDict 压缩类型: {compType}");
        }
    }

    internal static Dictionary<string, string> ParseHeaderAttributes(string xml)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in AttrRegex.Matches(xml))
        {
            string name = match.Groups[1].Value;
            string value = UnescapeXml(match.Groups[2].Value);
            map[name] = value;
        }
        return map;
    }

    private static string UnescapeXml(string raw)
    {
        return raw
            .Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&apos;", "'", StringComparison.Ordinal)
            .Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal)
            .Replace("&#10;", "\n", StringComparison.Ordinal)
            .Replace("&#13;", "\r", StringComparison.Ordinal);
    }

    private static Dictionary<string, (string StartTag, string EndTag)> ParseStyleSheet(string raw)
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return map;
        }

        string[] lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Split('\n');

        int i = 0;
        while (i + 2 < lines.Length)
        {
            string id = lines[i].Trim();
            if (id.Length > 0)
            {
                map[id] = (lines[i + 1], lines[i + 2]);
            }
            i += 3;
        }

        return map;
    }

    private static Encoding ResolveEncoding(string? encoding)
    {
        string norm = encoding?.Trim().ToUpperInvariant() ?? string.Empty;
        if (norm.Length == 0 || norm is "UTF-8" or "UTF8")
        {
            return Encoding.UTF8;
        }

        if (norm.StartsWith("UTF-16", StringComparison.Ordinal) || norm == "UTF16")
        {
            return Encoding.Unicode;
        }

        if (norm is "GBK" or "GB2312" or "GB18030")
        {
            try { return Encoding.GetEncoding("GB18030"); }
            catch { return Encoding.UTF8; }
        }

        if (norm == "BIG5")
        {
            try { return Encoding.GetEncoding("Big5"); }
            catch { return Encoding.UTF8; }
        }

        try { return Encoding.GetEncoding(norm); }
        catch { return Encoding.UTF8; }
    }

    internal static string NormalizeMddKey(string path)
    {
        string p = path.Trim();
        int qIdx = p.IndexOf('?');
        if (qIdx >= 0) p = p.Substring(0, qIdx);
        int hIdx = p.IndexOf('#');
        if (hIdx >= 0) p = p.Substring(0, hIdx);
        p = p.Replace('/', '\\');
        while (p.StartsWith(".\\", StringComparison.Ordinal))
        {
            p = p.Substring(2);
        }
        if (!p.StartsWith('\\'))
        {
            p = "\\" + p;
        }
        return p;
    }

    private static int ReadInt32Be(Stream stream)
    {
        Span<byte> buf = stackalloc byte[4];
        stream.ReadExactly(buf);
        return BinaryPrimitives.ReadInt32BigEndian(buf);
    }

    private static byte[] ReadFully(Stream stream, int count)
    {
        byte[] buf = new byte[count];
        stream.ReadExactly(buf);
        return buf;
    }
}

