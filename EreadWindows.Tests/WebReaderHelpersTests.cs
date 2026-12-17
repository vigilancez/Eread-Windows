using EreadWindows.Core.Dict;
using EreadWindows.Core.Documents;
using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public sealed class WebReaderHelpersTests
{
    [Fact]
    public void ResolveAddressInput_HandlesUrlsDomainsLocalPathsAndSearchEngines()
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
            @"C:\Books\RAZ_K\index.html",
            WebNavigationHelper.ResolveAddressInput("file:///C:/Books/RAZ_K/index.html", WebSearchEngineKind.Bing));

        Assert.Equal(
            @"C:\Books\RAZ K\index.html",
            WebNavigationHelper.ResolveAddressInput("\"C:\\Books\\RAZ K\\index.html\"", WebSearchEngineKind.Google));

        Assert.Equal(
            "https://www.bing.com/search?q=english%20essays",
            WebNavigationHelper.ResolveAddressInput("english essays", WebSearchEngineKind.Bing));

        Assert.Equal(
            "https://www.google.com/search?q=english%20essays",
            WebNavigationHelper.ResolveAddressInput("english essays", WebSearchEngineKind.Google));
    }

    [Fact]
    public void LocalWebMappingHelper_ParsesFileUrisChinesePathsDirectoriesAndRoundTripsVirtualUrls()
    {
        Assert.True(LocalWebMappingHelper.TryParseLocalInput(
            "file:///C:/Users/demo/K%E7%BA%A7%E5%88%AB/index.html?story=1#p2",
            out var encodedTarget));
        Assert.Equal(@"C:\Users\demo\K级别\index.html", encodedTarget.FilePath);
        Assert.Equal(@"C:\Users\demo\K级别", encodedTarget.FolderPath);
        Assert.Equal("?story=1#p2", encodedTarget.QueryAndFragment);
        Assert.Equal(@"C:\Users\demo\K级别\index.html?story=1#p2", encodedTarget.DisplayPath);
        Assert.StartsWith("local-", encodedTarget.VirtualHostName);
        Assert.EndsWith(".eread.local", encodedTarget.VirtualHostName);
        Assert.Equal($"https://{encodedTarget.VirtualHostName}/index.html?story=1#p2", encodedTarget.VirtualUrl);

        // Same folder with different casing/trailing slash must map to the identical deterministic host
        Assert.Equal(
            encodedTarget.VirtualHostName,
            LocalWebMappingHelper.BuildVirtualHostName(@"c:\users\demo\k级别\"));

        // Folder path resolution via directoryExists + fileExists delegates
        Assert.True(LocalWebMappingHelper.TryParseLocalInput(
            @"D:\Readers\MyBook",
            out var dirTarget,
            fileExists: p => p.Equals(@"D:\Readers\MyBook\index.html", StringComparison.OrdinalIgnoreCase),
            directoryExists: p => p.Equals(@"D:\Readers\MyBook", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(@"D:\Readers\MyBook\index.html", dirTarget.FilePath);

        // Round-trip virtual URL back to real display path
        var hostMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [encodedTarget.VirtualHostName] = encodedTarget.FolderPath
        };
        Assert.True(LocalWebMappingHelper.TryResolveVirtualUrlToDisplayPath(
            encodedTarget.VirtualUrl,
            hostMap,
            out string resolvedDisplay,
            out string resolvedFile));
        Assert.Equal(@"C:\Users\demo\K级别\index.html", resolvedFile);
        Assert.Equal(@"C:\Users\demo\K级别\index.html?story=1#p2", resolvedDisplay);
    }

    [Fact]
    public void DeriveShortTitleAndFormatWebSourceLabel_HandlesOnlineAndLocalPages()
    {
        Assert.Equal(
            "RAZ_K_互动绘本阅读器",
            WebNavigationHelper.DeriveShortTitleFromUrl(@"C:\Books\RAZ_K_互动绘本阅读器\index.html"));
        Assert.Equal(
            "chapter1",
            WebNavigationHelper.DeriveShortTitleFromUrl(@"C:\Books\RAZ_K_互动绘本阅读器\chapter1.html"));

        string onlineLabel = WebNavigationHelper.FormatWebSourceLabel(
            "How Memory Works",
            "https://www.theguardian.com/science/memory");
        Assert.Equal("How Memory Works (theguardian.com)", onlineLabel);

        string hostOnly = WebNavigationHelper.FormatWebSourceLabel(
            null,
            "https://www.bbc.com/news");
        Assert.Equal("bbc.com", hostOnly);

        string localLabel = WebNavigationHelper.FormatWebSourceLabel(
            "RAZ K #41 New Planet, New School · P3",
            @"C:\Books\RAZ_K_互动绘本阅读器\index.html");
        Assert.Equal("RAZ K #41 New Planet, New School · P3", localLabel);

        string virtualHostLabel = WebNavigationHelper.FormatWebSourceLabel(
            "RAZ K #41 New Planet, New School · P3",
            "https://local-abcdef123456.eread.local/index.html");
        Assert.Equal("RAZ K #41 New Planet, New School · P3", virtualHostLabel);
    }

    [Fact]
    public void StartPageBuilder_RendersSelectedEngineThemeAndLocalHtmlTipWithoutReaderMode()
    {
        string bingLight = WebStartPageBuilder.BuildHtml(darkMode: false, WebSearchEngineKind.Bing);
        Assert.Contains("Bing", bingLight);
        Assert.Contains("#FAF9F6", bingLight);
        Assert.Contains("https://www.bbc.com/news", bingLight);
        Assert.Contains(".html", bingLight);
        Assert.DoesNotContain("阅读模式", bingLight);

        string googleDark = WebStartPageBuilder.BuildHtml(darkMode: true, WebSearchEngineKind.Google);
        Assert.Contains("Google", googleDark);
        Assert.Contains("#141923", googleDark);
    }

    [Fact]
    public void SupportedReadingFormats_RecognizesLocalHtmlAsWebNotReflowable()
    {
        Assert.Contains(".html", SupportedReadingFormats.AllExtensions);
        Assert.Contains(".htm", SupportedReadingFormats.AllExtensions);
        Assert.True(SupportedReadingFormats.IsSupportedFile(@"C:\Books\index.html"));
        Assert.True(SupportedReadingFormats.IsSupportedFile(@"C:\Books\page.HTM"));
        Assert.Equal(ReadingDocumentKind.Web, SupportedReadingFormats.GetKind(@"C:\Books\index.html"));
        Assert.False(SupportedReadingFormats.IsReflowableFile(@"C:\Books\index.html"));
    }

    [Fact]
    public void ReaderTabManager_OpensDeduplicatesAndRestoresWebTabs()
    {
        var mgr = new ReaderTabManager();
        var webTab = mgr.OpenWebTab();
        Assert.True(webTab.IsWeb);
        Assert.Null(webTab.Url);
        Assert.Equal("英文精读起始页", webTab.Title);

        mgr.UpdateTabWebLocation(webTab.TabId, "https://aeon.co/essays/example", "An Aeon Essay");

        var (localTab, createdLocal) = mgr.OpenOrActivateWebUrl(@"C:\Books\RAZ_K\index.html");
        Assert.True(createdLocal);
        Assert.True(localTab.IsWeb);
        Assert.Equal("RAZ_K", localTab.Title);

        var (dedupedLocal, createdSecond) = mgr.OpenOrActivateWebUrl("file:///C:/Books/RAZ_K/index.html");
        Assert.False(createdSecond);
        Assert.Equal(localTab.TabId, dedupedLocal.TabId);

        var (missingLocalTab, _) = mgr.OpenOrActivateWebUrl(@"C:\Books\Missing\index.html");
        mgr.Activate(localTab.TabId);

        var exported = mgr.ExportPersistedTabs();

        var restored = new ReaderTabManager();
        var active = restored.RestoreFromPersisted(
            exported,
            mgr.ActiveTabId,
            fileExists: p => p.Equals(@"C:\Books\RAZ_K\index.html", StringComparison.OrdinalIgnoreCase),
            loadClipboardText: _ => null);

        Assert.NotNull(active);
        Assert.Equal(localTab.TabId, active!.TabId);
        Assert.Equal(2, restored.Count);
        Assert.Contains(restored.Tabs, t => t.Url == "https://aeon.co/essays/example" && t.Title == "An Aeon Essay");
        Assert.DoesNotContain(restored.Tabs, t => t.TabId == missingLocalTab.TabId);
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

    [Fact]
    public void WebReaderScriptBuilder_IncludesAltBoxMarqueeSelectionHooks()
    {
        string script = WebReaderScriptBuilder.BuildInjectedScript();
        Assert.Contains("__eread_marquee_box", script);
        Assert.Contains("extractWordsInBox", script);
        Assert.Contains("clearBoxSelection", script);
        Assert.Contains("e.altKey", script);
        Assert.Contains("boxSelection", script);
    }
}

