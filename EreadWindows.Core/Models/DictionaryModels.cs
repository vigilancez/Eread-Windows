namespace EreadWindows.Core.Models;

public sealed record MdictEntryMatch(
    string Headword,
    string Html
);

public sealed record LoadedDictionaryInfo(
    string Id,
    string Title,
    string FileName,
    string RelativePath,
    string FullPath,
    long EntryCount,
    long FileSizeBytes,
    bool HasMdd,
    bool HasExternalCss,
    bool Enabled
);

public sealed record DictionaryHit(
    string DictId,
    string DictTitle,
    string MatchedWord,
    bool IsLemmaMatch,
    IReadOnlyList<MdictEntryMatch> Entries
);

public sealed record DictionaryLookupResult(
    string Query,
    IReadOnlyList<DictionaryHit> Hits,
    IReadOnlyList<string> Suggestions,
    string CombinedHtml
);

public sealed class ResourcePayload
{
    public ResourcePayload(string mimeType, byte[] bytes)
    {
        MimeType = mimeType;
        Bytes = bytes;
    }

    public string MimeType { get; }
    public byte[] Bytes { get; }
}

