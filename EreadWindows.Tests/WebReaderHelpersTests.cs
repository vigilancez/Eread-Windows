using EreadWindows.Core.Dict;
using EreadWindows.Core.Documents;
using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public sealed class WebReaderHelpersTests
{
    [Fact]
    public void ResolveAddressInput_HandlesUrlsDomainsAndSearchEngines()
    {
        Assert.Null(WebNavigationHelper.ResolveAddressInput("   ", WebSearchEngineKind.Bing));

        Assert.Equal(
            "https://en.wikipedia.org/wiki/Reading",
            WebNavigationHelper.ResolveAddressInput("https://en.wikipedia.org/wiki/Reading", WebSearchEngineKind.Bing));

        Assert.Equal(
            "https://bbc.com/news",
            WebNavigationHelper.ResolveAddressInput("bbc.com/news", WebSearchEngineKind.Bing));

        Assert.Equal(
            "http://localhost:8080/test",
            WebNavigationHelper.ResolveAddressInput("localhost:8080/test", WebSearchEngineKind.Google));

        Assert.Equal(
            "https://www.bing.com/search?q=english%20essays",
            WebNavigationHelper.ResolveAddressInput("english essays", WebSearchEngineKind.Bing));

        Assert.Equal(
            "https://www.google.com/search?q=english%20essays",
            WebNavigationHelper.ResolveAddressInput("english essays", WebSearchEngineKind.Google));
    }

    [Fact]
    public void FormatWebSourceLabel_CombinesTitleAndCleanHost()
    {
        string label = WebNavigationHelper.FormatWebSourceLabel(
            "How Memory Works",
            "https://www.theguardian.com/science/memory");
        Assert.Equal("How Memory Works (theguardian.com)", label);

        string hostOnly = WebNavigationHelper.FormatWebSourceLabel(
            null,
            "https://www.bbc.com/news");
        Assert.Equal("bbc.com", hostOnly);
    }

    [Fact]
    public void StartPageBuilder_RendersSelectedEngineAndTheme()
    {
        string bingLight = WebStartPageBuilder.BuildHtml(darkMode: false, WebSearchEngineKind.Bing);
        Assert.Contains("Bing", bingLight);
        Assert.Contains("#FAF9F6", bingLight);
        Assert.Contains("https://www.bbc.com/news", bingLight);

        string googleDark = WebStartPageBuilder.BuildHtml(darkMode: true, WebSearchEngineKind.Google);
        Assert.Contains("Google", googleDark);
        Assert.Contains("#141923", googleDark);
    }

    [Fact]
    public void ArticleCleaner_SanitizesScriptsAndExtractsHeadingToc()
    {
        string raw = """
            <div class="body">
              <p>Lead paragraph for testing.</p>
              <script>alert('xss')</script>
              <h2 onclick="evil()">Background</h2>
              <p>More <a href="javascript:alert(1)">link</a> text.</p>
              <h3>Deep Dive</h3>
              <p>Final paragraph.</p>
            </div>
            """;

        var doc = WebArticleCleaner.BuildReaderDocument(
            title: "Sample Article",
            byline: "Jane Doe",
            siteName: "Example Journal",
            pageUrl: "https://example.org/articles/sample",
            rawBodyHtml: raw);

        Assert.Equal(ReadingDocumentKind.Web, doc.Kind);
        Assert.Equal("Sample Article", doc.Title);
        Assert.True(doc.HasToc);
        Assert.Equal(2, doc.TocItems.Count);
        Assert.Equal("Background", doc.TocItems[0].Title);
        Assert.Equal("Deep Dive", doc.TocItems[1].Title);

        string body = doc.Chapters[0].BodyHtml;
        Assert.DoesNotContain("<script>", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick=", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Example Journal", body);
        Assert.Contains("Jane Doe", body);
    }

    [Fact]
    public void ReaderTabManager_OpensUpdatesAndRestoresWebTabs()
    {
        var mgr = new ReaderTabManager();
        var webTab = mgr.OpenWebTab();
        Assert.True(webTab.IsWeb);
        Assert.Null(webTab.Url);
        Assert.Equal("英文精读起始页", webTab.Title);

        mgr.UpdateTabWebLocation(webTab.TabId, "https://aeon.co/essays/example", "An Aeon Essay");
        var exported = mgr.ExportPersistedTabs();

        var restored = new ReaderTabManager();
        var active = restored.RestoreFromPersisted(
            exported,
            mgr.ActiveTabId,
            fileExists: _ => false,
            loadClipboardText: _ => null);

        Assert.NotNull(active);
        Assert.True(active!.IsWeb);
        Assert.Equal("https://aeon.co/essays/example", active.Url);
        Assert.Equal("An Aeon Essay", active.Title);
    }

    [Fact]
    public void LookupHistoryStore_WebSourceRecordsContextAndSourceWithoutPdfPages()
    {
        using var store = new LookupHistoryStore();
        Assert.True(store.RecordLookup(
            "epiphany",
            LookupSource.Web,
            pdfPageNumber: 1,
            context: "She experienced a sudden epiphany while reading the essay.",
            sourceLabel: "An Aeon Essay (aeon.co)"));

        var entry = Assert.Single(store.Query(searchText: "aeon.co"));
        Assert.Empty(entry.Pages);
        Assert.Equal("An Aeon Essay (aeon.co)", entry.Source);
        Assert.Equal("She experienced a sudden epiphany while reading the essay.", entry.Context);
    }
}

