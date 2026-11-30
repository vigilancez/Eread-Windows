using EreadWindows.Core.Dict;
using Xunit;

namespace EreadWindows.Tests;

public class DictionaryCleanupTests
{
    [Fact]
    public void CleanSelectedLookupText_StripsSurroundingPunctuationAndWhitespace()
    {
        Assert.Equal("ubiquitous", HtmlResourceRewriter.CleanSelectedLookupText("  \"ubiquitous,\" \n"));
        Assert.Equal("self-evident", HtmlResourceRewriter.CleanSelectedLookupText("(self-evident)."));
        Assert.Equal("don't", HtmlResourceRewriter.CleanSelectedLookupText("don't!"));
        Assert.Equal("in spite of", HtmlResourceRewriter.CleanSelectedLookupText("  in\u00A0\n  spite   of; "));
        Assert.Equal("示例", HtmlResourceRewriter.CleanSelectedLookupText("「示例」。"));
        Assert.Equal("", HtmlResourceRewriter.CleanSelectedLookupText(" ... , ! "));
    }
}

