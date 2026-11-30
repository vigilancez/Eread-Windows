using System.Text.Json.Serialization;

namespace EreadWindows.Core.Models;

public enum LookupSource
{
    Pdf = 0,
    Dictionary = 1,
    Ai = 2,
    Manual = 3
}

public enum LookupHistorySortOrder
{
    FirstLookedUpDescending = 0,
    CountDescending = 1
}

public enum LookupHistoryExportFormat
{
    Json = 0,
    Csv = 1,
    Markdown = 2
}

/// <summary>
/// Minimal persisted record for a looked-up vocabulary word.
/// Only stores canonical word, global lookup count, deduplicated 1-based PDF pages, and first lookup timestamp.
/// </summary>
public sealed class LookupHistoryEntry
{
    [JsonPropertyName("word")]
    public string Word { get; set; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; set; } = 1;

    [JsonPropertyName("pages")]
    public List<int> Pages { get; set; } = new();

    [JsonPropertyName("firstLookedUpAt")]
    public DateTimeOffset FirstLookedUpAt { get; set; }

    public LookupHistoryEntry Clone() => new()
    {
        Word = Word,
        Count = Count,
        Pages = new List<int>(Pages),
        FirstLookedUpAt = FirstLookedUpAt
    };
}

public readonly record struct LookupHistorySummary(int UniqueWordCount, int TotalLookupCount);

