using System.Text.Json.Serialization;

namespace EreadWindows.Core.Models;

public enum LookupSource
{
    Pdf = 0,
    Dictionary = 1,
    Ai = 2,
    Manual = 3,
    Epub = 4,
    Text = 5,
    Markdown = 6,
    Clipboard = 7,
    Web = 8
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
/// Persisted record for a looked-up vocabulary word.
/// Stores canonical word, global lookup count, deduplicated 1-based PDF pages (PDF only),
/// first lookup timestamp, plus optional first-lookup source label and full paragraph context.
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

    [JsonPropertyName("source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; set; }

    [JsonPropertyName("context")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Context { get; set; }

    public LookupHistoryEntry Clone() => new()
    {
        Word = Word,
        Count = Count,
        Pages = new List<int>(Pages),
        FirstLookedUpAt = FirstLookedUpAt,
        Source = Source,
        Context = Context
    };
}

public readonly record struct LookupHistorySummary(int UniqueWordCount, int TotalLookupCount);
