using EreadWindows.Core.Documents;
using Xunit;

namespace EreadWindows.Tests;

public sealed class ReaderTabManagerTests
{
    [Fact]
    public void ShouldShowTabBar_OnlyWhenTwoOrMoreTabsOpen()
    {
        var mgr = new ReaderTabManager();
        Assert.False(mgr.ShouldShowTabBar);

        mgr.OpenOrActivateFile(@"C:\Books\a.pdf", ReadingDocumentKind.Pdf);
        Assert.Equal(1, mgr.Count);
        Assert.False(mgr.ShouldShowTabBar);

        mgr.OpenOrActivateClipboard("Hello English world.");
        Assert.Equal(2, mgr.Count);
        Assert.True(mgr.ShouldShowTabBar);

        mgr.CloseTab(mgr.ActiveTabId!);
        Assert.Equal(1, mgr.Count);
        Assert.False(mgr.ShouldShowTabBar);
    }

    [Fact]
    public void OpenOrActivateFile_DeduplicatesCaseInsensitivePath()
    {
        var mgr = new ReaderTabManager();
        var (first, created1) = mgr.OpenOrActivateFile(@"C:\Books\Sample.pdf", ReadingDocumentKind.Pdf);
        mgr.OpenOrActivateClipboard("Some temporary text");
        var (second, created2) = mgr.OpenOrActivateFile(@"c:\books\sample.pdf", ReadingDocumentKind.Pdf);

        Assert.True(created1);
        Assert.False(created2);
        Assert.Equal(first.TabId, second.TabId);
        Assert.Equal(first.TabId, mgr.ActiveTabId);
        Assert.Equal(2, mgr.Count);
    }

    [Fact]
    public void OpenOrActivateClipboard_CreatesIndependentTabsForDistinctText_AndDeduplicatesIdentical()
    {
        var mgr = new ReaderTabManager();
        var (clip1, created1) = mgr.OpenOrActivateClipboard("First article headline\nBody text here.");
        var (clip2, created2) = mgr.OpenOrActivateClipboard("Second article headline\nAnother body.");
        var (clip1Again, created3) = mgr.OpenOrActivateClipboard("  First article headline\r\nBody text here.  ");

        Assert.True(created1);
        Assert.True(created2);
        Assert.False(created3);
        Assert.Equal(2, mgr.Count);
        Assert.Equal("First article headline", clip1.Title);
        Assert.Equal("Second article headline", clip2.Title);
        Assert.Equal(clip1.TabId, clip1Again.TabId);
        Assert.Equal(clip1.TabId, mgr.ActiveTabId);
    }

    [Fact]
    public void CycleActive_WrapsForwardAndBackward()
    {
        var mgr = new ReaderTabManager();
        var (t1, _) = mgr.OpenOrActivateFile(@"C:\Books\1.pdf", ReadingDocumentKind.Pdf);
        var (t2, _) = mgr.OpenOrActivateFile(@"C:\Books\2.epub", ReadingDocumentKind.Epub);
        var (t3, _) = mgr.OpenOrActivateClipboard("Third snippet");

        Assert.Equal(t3.TabId, mgr.ActiveTabId);

        Assert.Equal(t1.TabId, mgr.CycleActive(1)!.TabId);
        Assert.Equal(t2.TabId, mgr.CycleActive(1)!.TabId);
        Assert.Equal(t1.TabId, mgr.CycleActive(-1)!.TabId);
        Assert.Equal(t3.TabId, mgr.CycleActive(-1)!.TabId);
    }

    [Fact]
    public void CloseTab_ActivatesAdjacentTab_AndKeepsActiveWhenClosingInactive()
    {
        var mgr = new ReaderTabManager();
        var (t1, _) = mgr.OpenOrActivateFile(@"C:\Books\1.pdf", ReadingDocumentKind.Pdf);
        var (t2, _) = mgr.OpenOrActivateFile(@"C:\Books\2.pdf", ReadingDocumentKind.Pdf);
        var (t3, _) = mgr.OpenOrActivateClipboard("Clip 3");

        mgr.Activate(t2.TabId);

        // Closing inactive tab t1 does not change active tab
        var (removed1, next1, changed1) = mgr.CloseTab(t1.TabId);
        Assert.Equal(t1.TabId, removed1!.TabId);
        Assert.Equal(t2.TabId, next1!.TabId);
        Assert.False(changed1);

        // Closing active tab t2 activates t3
        var (removed2, next2, changed2) = mgr.CloseTab(t2.TabId);
        Assert.Equal(t2.TabId, removed2!.TabId);
        Assert.Equal(t3.TabId, next2!.TabId);
        Assert.True(changed2);

        // Closing final tab returns null nextActive
        var (removed3, next3, changed3) = mgr.CloseTab(t3.TabId);
        Assert.Equal(t3.TabId, removed3!.TabId);
        Assert.Null(next3);
        Assert.True(changed3);
        Assert.Equal(0, mgr.Count);
    }

    [Fact]
    public void ExportAndRestore_PreservesFilesClipboardTabsPositionsAndSkipsMissing()
    {
        var mgr = new ReaderTabManager();
        var (pdf, _) = mgr.OpenOrActivateFile(@"C:\Books\Keep.pdf", ReadingDocumentKind.Pdf);
        mgr.UpdateActivePosition(12, 0.42);

        var (missing, _) = mgr.OpenOrActivateFile(@"C:\Books\Gone.epub", ReadingDocumentKind.Epub);
        mgr.UpdateActivePosition(3, 0.25);

        var (clip, _) = mgr.OpenOrActivateClipboard("Saved clipboard text", storageKey: "clip1.txt");
        mgr.UpdateActivePosition(0, 0.77);

        var exported = mgr.ExportPersistedTabs();
        string? savedActiveId = mgr.ActiveTabId;

        var restored = new ReaderTabManager();
        var active = restored.RestoreFromPersisted(
            exported,
            savedActiveId,
            fileExists: p => p.EndsWith("Keep.pdf", StringComparison.OrdinalIgnoreCase),
            loadClipboardText: key => key == "clip1.txt" ? "Saved clipboard text" : null);

        Assert.NotNull(active);
        Assert.Equal(2, restored.Count);
        Assert.Equal(clip.TabId, active!.TabId);
        Assert.Equal(0.77, active.ScrollRatio, 3);

        var restoredPdf = restored.FindById(pdf.TabId);
        Assert.NotNull(restoredPdf);
        Assert.Equal(12, restoredPdf!.PositionIndex);
        Assert.Equal(0.42, restoredPdf.ScrollRatio, 3);
        Assert.Null(restored.FindById(missing.TabId));
    }

    [Fact]
    public void DeriveClipboardTabTitle_TrimsAndTruncatesLongFirstLine()
    {
        string title = ReaderTabManager.DeriveClipboardTabTitle(
            "\n   This is a very long English article title that should be clipped cleanly\nSecond line");

        Assert.StartsWith("This is a very long English", title);
        Assert.EndsWith("…", title);
        Assert.True(title.Length <= 29);
    }

    [Fact]
    public void OpenOrActivateWebUrl_DeduplicatesLocalHtmlPaths_AcrossFileUriAndCasing()
    {
        var mgr = new ReaderTabManager();
        var (first, created1) = mgr.OpenOrActivateWebUrl(@"C:\Books\RAZ\index.html", "RAZ K");
        mgr.OpenOrActivateFile(@"C:\Books\Sample.pdf", ReadingDocumentKind.Pdf);

        var (second, created2) = mgr.OpenOrActivateWebUrl(@"c:\books\raz\index.html");
        var (third, created3) = mgr.OpenOrActivateWebUrl("file:///C:/Books/RAZ/index.html#page=14");

        Assert.True(created1);
        Assert.False(created2);
        Assert.False(created3);
        Assert.Equal(first.TabId, second.TabId);
        Assert.Equal(first.TabId, third.TabId);
        Assert.Equal(first.TabId, mgr.ActiveTabId);
        Assert.Equal(2, mgr.Count);
    }

    [Fact]
    public void ExportAndRestore_SkipsDeletedLocalHtmlWebTab_AndPreservesExistingLocalAndRemoteWebTabs()
    {
        var mgr = new ReaderTabManager();
        var (keepLocal, _) = mgr.OpenOrActivateWebUrl(@"C:\Books\RAZ\keep.html", "Keep Book");
        var (goneLocal, _) = mgr.OpenOrActivateWebUrl(@"C:\Books\RAZ\gone.html", "Gone Book");
        var (remoteWeb, _) = mgr.OpenOrActivateWebUrl("https://www.economist.com/", "Economist");

        var exported = mgr.ExportPersistedTabs();
        var restored = new ReaderTabManager();
        var active = restored.RestoreFromPersisted(
            exported,
            goneLocal.TabId,
            fileExists: p => p.EndsWith("keep.html", StringComparison.OrdinalIgnoreCase),
            loadClipboardText: _ => null);

        Assert.NotNull(active);
        Assert.Equal(2, restored.Count);
        Assert.NotNull(restored.FindById(keepLocal.TabId));
        Assert.NotNull(restored.FindById(remoteWeb.TabId));
        Assert.Null(restored.FindById(goneLocal.TabId));
    }
}

