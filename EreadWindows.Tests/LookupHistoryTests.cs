using System.Text.Json;
using EreadWindows.Core.Dict;
using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public class LookupHistoryTests
{
    private static DictionaryLookupResult MakeResult(
        string query,
        params (string MatchedWord, bool IsLemma)[] hits)
    {
        var list = hits.Select((h, i) => new DictionaryHit(
            DictId: $"dict-{i}",
            DictTitle: $"Dict {i}",
            MatchedWord: h.MatchedWord,
            IsLemmaMatch: h.IsLemma,
            Entries: new[] { new MdictEntryMatch(h.MatchedWord, "<p>def</p>") }
        )).ToList();

        return new DictionaryLookupResult(query, list, Array.Empty<string>(), "<html></html>");
    }

    [Fact]
    public void ZeroHitResult_IsIgnoredAndNotRecorded()
    {
        var now = new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.FromHours(8));
        using var store = new LookupHistoryStore(clock: () => now);

        var emptyResult = new DictionaryLookupResult("asdfqwer", Array.Empty<DictionaryHit>(), new[] { "ask" }, string.Empty);

        Assert.Null(LookupHistoryStore.ResolveCanonicalWord(emptyResult));
        Assert.False(store.RecordLookupResult(emptyResult, LookupSource.Pdf, pdfPageNumber: 5));
        Assert.Empty(store.Query());
        Assert.Equal(new LookupHistorySummary(0, 0), store.GetSummary());
    }

    [Fact]
    public void CanonicalWord_FollowsDictionaryHeadwordAndLemmaMerging()
    {
        var now = new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.FromHours(8));
        using var store = new LookupHistoryStore(clock: () => now);

        // Exact direct match on "abandon" on page 12
        Assert.True(store.RecordLookupResult(MakeResult("Abandon", ("abandon", false)), LookupSource.Pdf, 12));

        // Lemmatized hit: "abandons" -> "abandon" on page 45
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookupResult(MakeResult("abandons", ("abandon", true)), LookupSource.Pdf, 45));

        // Direct standalone entry "running" stays separate even if another dictionary returned lemma "run"
        now = now.AddMinutes(1);
        var runningResult = MakeResult("running", ("run", true), ("running", false));
        Assert.True(store.RecordLookupResult(runningResult, LookupSource.Pdf, 18));

        var items = store.Query();
        Assert.Equal(2, items.Count);

        var abandon = items.Single(x => x.Word == "abandon");
        Assert.Equal(2, abandon.Count);
        Assert.Equal(new[] { 12, 45 }, abandon.Pages);

        var running = items.Single(x => x.Word == "running");
        Assert.Equal(1, running.Count);
        Assert.Equal(new[] { 18 }, running.Pages);
    }

    [Fact]
    public void Pages_OnlyRecordedForPdfSource_AndDeduplicatedSorted()
    {
        var now = new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.FromHours(8));
        using var store = new LookupHistoryStore(clock: () => now);

        // Dictionary, AI, Manual, EPUB, TXT, Markdown, Clipboard sources never bind a PDF page even if a page arg is passed
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Dictionary, pdfPageNumber: 99));
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Ai, pdfPageNumber: 77));
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Manual, pdfPageNumber: 55));
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Epub, pdfPageNumber: 3, context: "Epub paragraph.", sourceLabel: "Novel · 第3章"));
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Text, pdfPageNumber: 1, context: "Text paragraph.", sourceLabel: "Notes (TXT)"));
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Clipboard, pdfPageNumber: 1, context: "Clipboard paragraph.", sourceLabel: "剪贴板 · News"));

        var entry = Assert.Single(store.Query());
        Assert.Equal(6, entry.Count);
        Assert.Empty(entry.Pages);

        // Now look up in PDF on pages 45, 12, and 45 again (after debounce)
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Pdf, pdfPageNumber: 45));
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Pdf, pdfPageNumber: 12));
        now = now.AddMinutes(2);
        Assert.True(store.RecordLookup("ephemeral", LookupSource.Pdf, pdfPageNumber: 45));

        entry = Assert.Single(store.Query());
        Assert.Equal(9, entry.Count);
        Assert.Equal(new[] { 12, 45 }, entry.Pages);
    }

    [Fact]
    public void FirstLookedUpAt_NeverOverwrittenOnRepeatLookups()
    {
        var firstTime = new DateTimeOffset(2026, 11, 30, 20, 15, 0, TimeSpan.FromHours(8));
        var now = firstTime;
        using var store = new LookupHistoryStore(clock: () => now);

        Assert.True(store.RecordLookup("ubiquitous", LookupSource.Pdf, 3));

        now = firstTime.AddHours(3);
        Assert.True(store.RecordLookup("UBIQUITOUS", LookupSource.Pdf, 20));

        now = firstTime.AddDays(1);
        Assert.True(store.RecordLookup("ubiquitous", LookupSource.Ai));

        var entry = Assert.Single(store.Query());
        Assert.Equal("ubiquitous", entry.Word);
        Assert.Equal(3, entry.Count);
        Assert.Equal(firstTime, entry.FirstLookedUpAt);
    }

    [Fact]
    public void AntiDuplicateDebounce_IgnoresSameLocationWithin60Seconds_AllowsDifferentPageOrAfter60s()
    {
        var now = new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.FromHours(8));
        using var store = new LookupHistoryStore(duplicateDebounceWindow: TimeSpan.FromSeconds(60), clock: () => now);

        Assert.True(store.RecordLookup("resilient", LookupSource.Pdf, 10));

        // 25s later on exact same PDF page -> debounced!
        now = now.AddSeconds(25);
        Assert.False(store.RecordLookup("resilient", LookupSource.Pdf, 10));
        Assert.Equal(1, Assert.Single(store.Query()).Count);

        // 10s later on DIFFERENT PDF page -> counted!
        now = now.AddSeconds(10);
        Assert.True(store.RecordLookup("resilient", LookupSource.Pdf, 11));
        var entry = Assert.Single(store.Query());
        Assert.Equal(2, entry.Count);
        Assert.Equal(new[] { 10, 11 }, entry.Pages);

        // 60s later on same page 11 -> counted!
        now = now.AddSeconds(60);
        Assert.True(store.RecordLookup("resilient", LookupSource.Pdf, 11));
        entry = Assert.Single(store.Query());
        Assert.Equal(3, entry.Count);
        Assert.Equal(new[] { 10, 11 }, entry.Pages);
    }

    [Fact]
    public void Query_SupportsSortOrderMinCountAndSearchByWordOrPage()
    {
        var t0 = new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.FromHours(8));
        var now = t0;
        using var store = new LookupHistoryStore(clock: () => now);

        store.RecordLookup("alpha", LookupSource.Pdf, 5);
        now = t0.AddMinutes(5);
        store.RecordLookup("alpha", LookupSource.Pdf, 9);
        now = t0.AddMinutes(10);
        store.RecordLookup("alpha", LookupSource.Pdf, 14);

        now = t0.AddMinutes(20);
        store.RecordLookup("beta", LookupSource.Pdf, 42);
        now = t0.AddMinutes(25);
        store.RecordLookup("beta", LookupSource.Ai);

        now = t0.AddMinutes(30);
        store.RecordLookup("gamma", LookupSource.Dictionary);

        // Default sort: FirstLookedUpDescending -> gamma, beta, alpha
        var byFirst = store.Query();
        Assert.Equal(new[] { "gamma", "beta", "alpha" }, byFirst.Select(e => e.Word).ToArray());

        // Count sort -> alpha (3), beta (2), gamma (1)
        var byCount = store.Query(sortOrder: LookupHistorySortOrder.CountDescending);
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, byCount.Select(e => e.Word).ToArray());

        // Min count >= 2 -> beta, alpha (sorted by first lookup desc)
        var min2 = store.Query(minCount: 2);
        Assert.Equal(new[] { "beta", "alpha" }, min2.Select(e => e.Word).ToArray());

        // Search by word substring
        var searchWord = store.Query(searchText: "ALP");
        Assert.Equal("alpha", Assert.Single(searchWord).Word);

        // Search by PDF page number
        var searchPage = store.Query(searchText: "42");
        Assert.Equal("beta", Assert.Single(searchPage).Word);
    }

    [Fact]
    public void Persistence_WritesExactFourFieldJsonArray_AndReloadsCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "EreadWindows_Test_" + Guid.NewGuid().ToString("N"));
        string filePath = Path.Combine(tempDir, "lookup_history.json");

        try
        {
            var t1 = new DateTimeOffset(2026, 11, 30, 21, 30, 15, TimeSpan.FromHours(8));
            var now = t1;

            using (var store = new LookupHistoryStore(filePath, clock: () => now))
            {
                store.RecordLookup("nuance", LookupSource.Pdf, 33);
                now = t1.AddMinutes(5);
                store.RecordLookup("nuance", LookupSource.Pdf, 7);
                now = t1.AddMinutes(10);
                store.RecordLookup("pragmatic", LookupSource.Ai);
                store.FlushSave();
            }

            Assert.True(File.Exists(filePath));
            string rawJson = File.ReadAllText(filePath);
            using (var doc = JsonDocument.Parse(rawJson))
            {
                Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
                Assert.Equal(2, doc.RootElement.GetArrayLength());

                foreach (var obj in doc.RootElement.EnumerateArray())
                {
                    var propNames = obj.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
                    Assert.Equal(new[] { "count", "firstLookedUpAt", "pages", "word" }, propNames);
                }
            }

            using (var reloaded = new LookupHistoryStore(filePath))
            {
                reloaded.Load();
                var items = reloaded.Query();
                Assert.Equal(2, items.Count);

                var nuance = items.Single(e => e.Word == "nuance");
                Assert.Equal(2, nuance.Count);
                Assert.Equal(new[] { 7, 33 }, nuance.Pages);
                Assert.Equal(t1, nuance.FirstLookedUpAt);

                var pragmatic = items.Single(e => e.Word == "pragmatic");
                Assert.Equal(1, pragmatic.Count);
                Assert.Empty(pragmatic.Pages);

                // Remove single word & clear
                Assert.True(reloaded.RemoveWord("pragmatic"));
                Assert.Single(reloaded.Query());
                reloaded.Clear();
                Assert.Empty(reloaded.Query());
            }

            Assert.Equal("[]", File.ReadAllText(filePath).Trim());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Exporters_FormatJsonCsvAndMarkdownProperly()
    {
        var t = new DateTimeOffset(2026, 11, 30, 21, 30, 0, TimeSpan.FromHours(8));
        var entries = new List<LookupHistoryEntry>
        {
            new()
            {
                Word = "abandon",
                Count = 3,
                Pages = new List<int> { 12, 45 },
                Source = "BookA · P.12",
                Context = "They had to abandon the ship before dawn.",
                FirstLookedUpAt = t
            },
            new()
            {
                Word = "a, \"quoted\" | phrase",
                Count = 1,
                Pages = new List<int>(),
                Source = "Novel · 第2章",
                Context = "He used a, \"quoted\" | phrase here.",
                FirstLookedUpAt = t.AddMinutes(5)
            }
        };

        // JSON
        string json = LookupHistoryExporter.Export(entries, LookupHistoryExportFormat.Json);
        var roundTrip = JsonSerializer.Deserialize<List<LookupHistoryEntry>>(json);
        Assert.NotNull(roundTrip);
        Assert.Equal(2, roundTrip!.Count);
        Assert.Equal(new[] { 12, 45 }, roundTrip[0].Pages);
        Assert.Equal("BookA · P.12", roundTrip[0].Source);
        Assert.Equal("They had to abandon the ship before dawn.", roundTrip[0].Context);

        // CSV
        string csv = LookupHistoryExporter.Export(entries, LookupHistoryExportFormat.Csv);
        Assert.Contains("word,count,pages,source,context,firstLookedUpAt", csv);
        Assert.Contains("abandon,3,\"12, 45\",BookA · P.12,They had to abandon the ship before dawn.,2026-11-30T21:30:00+08:00", csv);
        Assert.Contains("\"a, \"\"quoted\"\" | phrase\",1,,Novel · 第2章,\"He used a, \"\"quoted\"\" | phrase here.\",2026-11-30T21:35:00+08:00", csv);

        // Markdown
        string md = LookupHistoryExporter.Export(entries, LookupHistoryExportFormat.Markdown);
        Assert.Contains("| Word | Count | PDF Pages | Source | Context | First Looked Up |", md);
        Assert.Contains("| abandon | 3 | 12, 45 | BookA · P.12 | They had to abandon the ship before dawn. |", md);
        Assert.Contains("| a, \"quoted\" \\| phrase | 1 | - | Novel · 第2章 | He used a, \"quoted\" \\| phrase here. |", md);
    }

    [Fact]
    public void FirstLookupContextAndSource_ArePreserved_AndBackfilledOnceIfInitiallyMissing()
    {
        var now = new DateTimeOffset(2026, 12, 1, 22, 0, 0, TimeSpan.FromHours(8));
        using var store = new LookupHistoryStore(clock: () => now);

        // 1. Word looked up first in EPUB with full paragraph -> locked in
        Assert.True(store.RecordLookup(
            "serendipity",
            LookupSource.Epub,
            pdfPageNumber: null,
            context: "Finding that bookshop was pure   serendipity.\nWe stayed for hours.",
            sourceLabel: "Travelogue · 第4章"));

        // 2. Subsequent lookup in PDF must NOT overwrite first context/source, though it does add PDF page
        now = now.AddMinutes(5);
        Assert.True(store.RecordLookup(
            "serendipity",
            LookupSource.Pdf,
            pdfPageNumber: 22,
            context: "Another completely different sentence.",
            sourceLabel: "Essay · P.22"));

        var serendipity = store.Query(searchText: "Travelogue").Single();
        Assert.Equal("serendipity", serendipity.Word);
        Assert.Equal(2, serendipity.Count);
        Assert.Equal(new[] { 22 }, serendipity.Pages);
        Assert.Equal("Travelogue · 第4章", serendipity.Source);
        Assert.Equal("Finding that bookshop was pure serendipity. We stayed for hours.", serendipity.Context);

        // 3. Word looked up first manually (no context), then in clipboard (has context) -> backfills once
        now = now.AddMinutes(5);
        Assert.True(store.RecordLookup("eloquent", LookupSource.Manual, sourceLabel: "手动搜索"));
        var beforeBackfill = store.Query(searchText: "eloquent").Single();
        Assert.Null(beforeBackfill.Context);
        Assert.Equal("手动搜索", beforeBackfill.Source);

        now = now.AddMinutes(5);
        Assert.True(store.RecordLookup(
            "eloquent",
            LookupSource.Clipboard,
            context: "Her speech was remarkably eloquent and moving.",
            sourceLabel: "剪贴板 · Commencement"));

        // Third lookup should NOT overwrite the backfilled context
        now = now.AddMinutes(5);
        Assert.True(store.RecordLookup(
            "eloquent",
            LookupSource.Text,
            context: "A later paragraph that should not replace first context.",
            sourceLabel: "Notes (TXT)"));

        var eloquent = store.Query(searchText: "remarkably").Single();
        Assert.Equal("eloquent", eloquent.Word);
        Assert.Equal(3, eloquent.Count);
        Assert.Empty(eloquent.Pages);
        Assert.Equal("剪贴板 · Commencement", eloquent.Source);
        Assert.Equal("Her speech was remarkably eloquent and moving.", eloquent.Context);
    }
}

